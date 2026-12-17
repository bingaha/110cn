using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record Client110CardLotterySupport(Client110CardLotteryCatalog? Resource)
{
    public Client110CardLotteryCatalog? Catalog => Resource is { SupportsRabbitEvent: true } ? Resource : null;
    public string? DisabledReason => Resource switch
    {
        null => "Card lottery script absent",
        { SupportsRabbitEvent: false } => "Single-ticket card lottery requires new event rules and account state. Event 2699 disabled",
        _ => null
    };

    public static Client110CardLotterySupport Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        try
        {
            return new(Client110CardLotteryResourceCatalog.Load(pvf, templates));
        }
        catch (FileNotFoundException ex) when (ex.FileName == Client110CardLotteryResourceCatalog.ResourcePath)
        {
            return new(Resource: null);
        }
    }
}

public static class Client110CardLotteryModule
{
    public static Client110CardLotteryProjection ToProjection(Client110CardLotteryState state)
    {
        var normalized = state.Normalize();
        var slots = ImmutableArray.CreateBuilder<Client110CardLotterySlot>(6);
        for (int i = 0; i < 6; i++)
        {
            int isOpened = normalized.OpenedSlots[i] != 0 ? 1 : 0;
            int cardType = isOpened != 0 ? normalized.DeckCardTypes[i] : 0;
            slots.Add(new Client110CardLotterySlot(cardType, isOpened));
        }

        return new Client110CardLotteryProjection(
            normalized.GameType,
            normalized.GameState,
            slots.MoveToImmutable(),
            normalized.CardSetUsedCounts,
            normalized.Mission0Points,
            normalized.Mission0Claimed,
            normalized.Mission1Points,
            normalized.Mission1Claimed,
            normalized.CurrentCardSetIndex,
            normalized.HiddenRewardTriggered);
    }

    public static IFrameHandler CommandHandler(bool enabled = true)
        => LocalSessionProjectionGate.Serialize(new Handler(enabled));

    public static async ValueTask ProjectAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        var snapshot = context.Session.Snapshot;
        if (snapshot.Get<LocalAccountSnapshot>() is not { Selected: not null } account
            || !Client110CardLotteryRules.CanInteract(account, snapshot))
        {
            return;
        }

        Client110CardLotteryState state = Client110CardLotteryState.Empty;
        try
        {
            var effect = await context.Session.SubmitAsync(
                new Client110CardLotteryCommand(packet.Sequence, Client110CardLotteryCommand.ProjectAction, 0), token);
            if (effect.Outcome is Client110CardLotteryOutcome { Accepted: true } outcome)
                state = outcome.State;
        }
        catch (NotSupportedException)
        {
            // Minimal test harness without Client110CardLotteryExecutor: project empty initial state.
        }

        await Client110FestivalItemsModule.SendNoticeAsync(
            context,
            Client110FestivalItemsPackets.CardLotteryNoticeOpcode,
            packet.Sequence,
            Client110FestivalItemsPackets.CardLotteryNotice79(ToProjection(state)),
            token);
    }

    private sealed class Handler(bool enabled) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!enabled)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.CardLotteryOpcode,
                    packet.Sequence, Client110FestivalItemsPackets.CardLotteryRejected3(), token);
                return new("Client110CardLotteryRejected", "Card lottery event 2699 is inactive");
            }
            Client110CardLotteryRequest request;
            try
            {
                request = Client110FestivalItemsPackets.ReadCardLottery110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context,
                    Client110FestivalItemsPackets.CardLotteryOpcode,
                    packet.Sequence,
                    Client110FestivalItemsPackets.CardLotteryRejected3(),
                    token);
                return new("Client110CardLotteryRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new Client110CardLotteryCommand(packet.Sequence, request.Action, request.Param), token);
            var outcome = effect.Outcome as Client110CardLotteryOutcome
                ?? throw new ProtocolException("Card lottery owner omitted its command outcome");

            if (!outcome.Accepted)
            {
                var rejectFrames = new List<(byte Class, ushort Opcode, byte[] Body)>
                {
                    (0, Client110FestivalItemsPackets.CardLotteryNoticeOpcode,
                        Client110FestivalItemsPackets.CardLotteryNotice79(ToProjection(outcome.State))),
                    (1, Client110FestivalItemsPackets.CardLotteryOpcode,
                        Client110FestivalItemsPackets.CardLotteryRejected3())
                };
                if (outcome.Reason == "Visible mailbox is full")
                {
                    rejectFrames.Add((0, LocalServerNoticePackets.Opcode,
                        LocalServerNoticePackets.Announcement("角色邮箱已满，请先清理邮件后再参与瑞兔送福。")));
                }

                await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, rejectFrames, token);
                await context.RecordResultAsync("Client110CardLotteryRejected", JsonSerializer.Serialize(new
                {
                    request.Action,
                    request.Param,
                    outcome.Reason
                }));
                return new("Client110CardLotteryRejected", outcome.Reason);
            }

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Before is { } before && outcome.Assets is { } assets)
            {
                foreach (var frame in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(before, assets))
                    bodies.Add((0, frame.Opcode, frame.Body));
                if (Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(before, assets) is { } cargoChange)
                    bodies.Add((0, Client110EntryPackets.CargoNoticeOpcode, cargoChange));
                if (!SameCommonInventory(before, assets))
                    bodies.Add((0, Client110EntryPackets.CargoNoticeOpcode, Client110FestivalItemsModule.CommonInventoryPacket188(assets)));
            }

            bodies.Add((1, Client110FestivalItemsPackets.CardLotteryOpcode,
                Client110FestivalItemsPackets.CardLotteryAccepted13(request.Action, 0, request.Param)));
            bodies.Add((0, Client110FestivalItemsPackets.CardLotteryNoticeOpcode,
                Client110FestivalItemsPackets.CardLotteryNotice79(ToProjection(outcome.State))));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);

            if (outcome.MailDelivered)
            {
                try
                {
                    var alarmEffect = await context.Session.SubmitAsync(new LocalMailAlarmCommand(), token);
                    if (alarmEffect.Outcome is LocalMailAlarmOutcome { Plan: { } plan })
                    {
                        if (plan.Count is { } count)
                        {
                            await Client110FestivalItemsModule.SendNoticeAsync(
                                context, 99, packet.Sequence, LocalMailPackets.AlarmCount(count), token);
                        }
                        await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan), token);
                    }
                }
                catch (NotSupportedException)
                {
                    // Minimal test harness without LocalMailboxPresentationExecutor.
                }
            }

            await context.RecordResultAsync("Client110CardLotteryApplied", JsonSerializer.Serialize(new
            {
                request.Action,
                request.Param,
                outcome.State.GameType,
                outcome.State.GameState,
                outcome.State.CurrentCardSetIndex,
                outcome.State.HiddenRewardTriggered,
                outcome.MailDelivered
            }));
            return new("Client110CardLotteryApplied");
        }

        private static bool SameCommonInventory(LocalAssetsSnapshot before, LocalAssetsSnapshot after)
        {
            var left = before.Items.Where(r => r.Location == LocalItemRules.CommonInventoryLocation).OrderBy(r => r.Slot).ToArray();
            var right = after.Items.Where(r => r.Location == LocalItemRules.CommonInventoryLocation).OrderBy(r => r.Slot).ToArray();
            if (left.Length != right.Length)
                return false;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i].Slot != right[i].Slot
                    || left[i].Template.TemplateId != right[i].Template.TemplateId
                    || left[i].Count != right[i].Count)
                {
                    return false;
                }
            }
            return true;
        }
    }
}
