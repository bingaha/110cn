using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed record Client110ReturnSupport(Client110ReturnCatalog? Catalog, string? DisabledReason = null)
{
    // N1977 requires a daily mission and N1978 has only three slots. Keep the new
    // campaign out of both legacy projection and account initialization.
    internal static Client110ReturnSupport FromCatalog(Client110ReturnCatalog catalog)
        => catalog.Layout == Client110ReturnLayout.DailyAndThreeMilestones
            ? new(catalog) : new(Catalog: null, DisabledReason: catalog.Layout.ToString());

    public static Client110ReturnSupport Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates,
        Client110FameCatalog fame, ILocalCollectBoxes? collectBoxes)
    {
        uint Compute(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
            => fame.ComputeFame(account, account.Selected!, assets, collectBoxes);
        try { return FromCatalog(Client110ReturnResourceCatalog.Load(pvf, templates) with { FameResolver = Compute }); }
        catch (FileNotFoundException) { return new(Catalog: null); }
    }
}

internal static class Client110ReturnModule
{
    internal static IFrameHandler CommandHandler(Client110ReturnCatalog catalog,
        Client110GuildStateStore? guildState = null, ILocalGuildStore? guildStore = null)
        => LocalSessionProjectionGate.Serialize(new Handler(catalog, guildState, guildStore));

    private static readonly ConditionalWeakTable<GameSession, LastProjection> LastProjections = new();
    private sealed class LastProjection
    {
        public long Epoch { get; set; }
        public ushort Character { get; set; }
        public byte[][] Bodies { get; set; } = [];
    }

    internal static IFrameHandler AfterAction(IFrameHandler inner, Client110ReturnCatalog catalog)
        => new ActivityProjection(inner, catalog);

    internal static async ValueTask ProjectAsync(WirePacket packet, RouteContext context, Client110ReturnCatalog catalog,
        CancellationToken token, bool dedupe = true)
    {
        var snapshot = context.Session.Snapshot;
        if (snapshot.Get<LocalAccountSnapshot>() is not { Selected: not null } account
            || !Client110ReturnRules.IsReadyTownOrSpecialLobby(account, snapshot))
            return;
        var effect = await context.Session.SubmitAsync(
            new Client110ReturnCommand(packet.Sequence, Client110ReturnOperation.Project, 0), token);
        if (effect.Outcome is Client110ReturnOutcome { Accepted: true } outcome)
            await SendProjectionAsync(context, packet.Sequence, catalog, outcome, token, dedupe);
    }

    private sealed class ActivityProjection(IFrameHandler inner, Client110ReturnCatalog catalog) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var beforeSnapshot = context.Session.Snapshot;
            var before = beforeSnapshot.Get<LocalAccountSnapshot>();
            bool wasReady = before is not null && Client110ReturnRules.IsReadyTownOrSpecialLobby(before, beforeSnapshot);
            var result = await inner.HandleAsync(packet, context, token);
            var afterSnapshot = context.Session.Snapshot;
            if (afterSnapshot.Get<LocalAccountSnapshot>() is { Selected: { } character } after
                && Client110ReturnRules.IsReadyTownOrSpecialLobby(after, afterSnapshot)
                && (!wasReady || before?.Selected?.Revision != character.Revision
                    || result.Outcome is "LocalEntryTownEntered" or "LocalEntryTownReady" or "LocalEntrySpecialLobbyReady"))
            {
                await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                {
                    await ProjectAsync(packet, context, catalog, token);
                    return result;
                });
            }
            return result;
        }
    }

    private sealed class Handler(Client110ReturnCatalog catalog,
        Client110GuildStateStore? guildState, ILocalGuildStore? guildStore) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110ReturnRequest request;
            try { request = Client110ReturnPackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Reply(false);
                return new("Client110ReturnRejected", ex.Message);
            }

            if (request.Operation == (int)Client110ReturnOperation.Project || !Enum.IsDefined((Client110ReturnOperation)request.Operation))
            {
                await Reply(false);
                return new("Client110ReturnRejected", "Unsupported client return operation");
            }

            var effect = await context.Session.SubmitAsync(
                new Client110ReturnCommand(packet.Sequence, (Client110ReturnOperation)request.Operation, request.Parameter), token);
            var outcome = effect.Outcome as Client110ReturnOutcome
                ?? throw new ProtocolException("Return owner did not supply a command outcome");
            if (!outcome.Accepted)
            {
                if (outcome.ReturnState is { } rejectedState && rejectedState.Active(outcome.At))
                {
                    if (rejectedState.Day == Client110ReturnState.DayAt(outcome.At))
                        await SendProjectionAsync(context, packet.Sequence, catalog, outcome, token);
                    else
                        await ProjectAsync(packet, context, catalog, token, dedupe: false);
                }
                await Reply(false);
                return new("Client110ReturnRejected", outcome.Reason);
            }

            if (outcome.Before is { } before && outcome.Assets is { } assets && !LocalItemRules.SameAssets(before, assets))
            {
                var changed = Client110AssetsSkillsModule.BuildBagViews(assets, 0);
                await Client110FestivalItemsModule.SendNoticeAsync(context, 13, packet.Sequence,
                    Client110AssetsPackets.OrdinaryBag(Client110FestivalItemsModule.ClampGoldU32(assets.Gold), checked((uint)assets.Coin),
                        changed, assets.BagExpansion), token);
                if (Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(before, assets) is { } cargo)
                    await Client110FestivalItemsModule.SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence, cargo, token);
            }
            if (outcome.GuildCoins > 0 && guildState is not null && outcome.Account is { } memberAccount)
            {
                var guild = guildStore is null ? null : await guildStore.ReadGuildAsync(memberAccount, token);
                await Client110GuildHallModule.ProjectTownHallAsync(context, guild, guildState, packet.Sequence, token);
            }
            await SendProjectionAsync(context, packet.Sequence, catalog, outcome, token);
            await Reply(true);
            return new("Client110ReturnApplied");

            ValueTask Reply(bool ok) => Client110FestivalItemsModule.SendAckAsync(context, Client110ReturnPackets.Opcode,
                packet.Sequence, Client110ReturnPackets.Ack(ok), token);
        }
    }

    private static async ValueTask SendProjectionAsync(RouteContext context, ushort sequence,
        Client110ReturnCatalog catalog, Client110ReturnOutcome outcome, CancellationToken token, bool dedupe = false)
    {
        var state = outcome.ReturnState;
        if (state is null || !state.Active(outcome.At))
        {
            await SendAsync([(0, Client110ReturnPackets.StatusOpcode, Client110ReturnPackets.Status(false, 0, false))]);
            return;
        }

        // 必须下发全部非每日任务行（不能过滤掉 Progress==0 && State==0）：
        // 客户端 0x1c1b0c0 遍历 N1808 100 行反查 PVF 动态生成顶部等级进度刻度，过滤未开始任务会导致 15~110 级刻度缺失。
        var missions = catalog.Missions.Values.Where(mission => !mission.Daily).OrderBy(mission => mission.Id)
            .Select(mission =>
            {
                int count = state.Progress.GetValueOrDefault(mission.Id);
                return new Client110ReturnMissionView(mission.Id, count,
                    state.ClaimedMissions.Contains(mission.Id) ? 2 : count >= mission.Count ? 1 : 0);
            }).ToArray();
        var daily = catalog.Missions.Values.Single(mission => mission.Daily);
        var dailyView = new Client110ReturnMissionView(daily.Id, state.DailyProgress,
            state.DailyClaimed ? 2 : state.DailyProgress >= daily.Count ? 1 : 0);
        int cleared = state.CompletedMissions(catalog);
        uint AccumulatedStatus(int threshold)
            => state.ClaimedAccumulated.Contains(threshold) ? 2u : cleared >= threshold ? 1u : 0u;
        await SendAsync(
        [
            // N1807 repaints the panel; N1808 only updates the native mission buffer.
            (0, Client110ReturnPackets.MissionsOpcode, Client110ReturnPackets.Missions(missions)),
            (0, Client110ReturnPackets.StatusOpcode, Client110ReturnPackets.Status(true,
                checked((uint)state.EndsAt), state.PanelOpened, state.WelcomeClaimed)),
            (0, Client110ReturnPackets.DailyOpcode, Client110ReturnPackets.Daily(dailyView)),
            (0, Client110ReturnPackets.AccumulatedOpcode, Client110ReturnPackets.Accumulated(
                checked((ushort)cleared), AccumulatedStatus(10), AccumulatedStatus(20), AccumulatedStatus(30)))
        ]);

        async ValueTask SendAsync((byte Class, ushort Opcode, byte[] Body)[] packets)
        {
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var last = LastProjections.GetValue(context.Session, static _ => new LastProjection());
            bool same = account?.Selected is { } current && last.Character == current.Id && last.Epoch == account.Epoch
                && last.Bodies.Length == packets.Length
                && packets.Select((packet, index) => packet.Body.AsSpan().SequenceEqual(last.Bodies[index])).All(equal => equal);
            if (!dedupe || !same)
                await Client110FestivalItemsModule.SendAllAsync(context, sequence, packets, token);
            if (account?.Selected is { } character)
            {
                last.Character = character.Id;
                last.Epoch = account.Epoch;
                last.Bodies = packets.Select(packet => packet.Body).ToArray();
            }
        }
    }
}
