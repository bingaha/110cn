using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public enum Client110CardLotteryCardType
{
    None = 0,
    Normal1 = 1,
    Normal2 = 2,
    Normal3 = 3,
    Gold1 = 4,
    Gold2 = 5,
    Gold3 = 6,
    Gold4 = 7,
    Joker = 8
}

public sealed record Client110CardLotteryRewardSpec(LocalItemTemplate Template, uint Count);

public sealed record Client110CardLotteryMission(
    int Index,
    string MissionType,
    int Condition,
    int TargetPoint,
    Client110CardLotteryRewardSpec Reward)
{
    public int RepeatCount { get; init; } = 1;
}

public sealed record Client110CardLotterySpecialSet(
    int Index,
    Client110CardLotteryCardType Card1,
    Client110CardLotteryCardType Card2,
    int JokerProb,
    int JokerMaxCount,
    Client110CardLotteryRewardSpec JokerReward);

public sealed record Client110CardLotteryCardSet(
    int Index,
    Client110CardLotteryCardType Card1,
    Client110CardLotteryCardType Card2,
    int Prob,
    byte MaxCount,
    Client110CardLotteryRewardSpec Reward,
    Client110CardLotteryRewardSpec HiddenReward,
    int JokerProb,
    int JokerMaxCount,
    Client110CardLotteryRewardSpec JokerReward,
    int RewardGrade);

public sealed record Client110CardLotteryCatalog(
    LocalItemTemplate NormalTicket,
    LocalItemTemplate? HiddenTicket,
    int SpecialCardSetIndex,
    Client110CardLotterySpecialSet SpecialSet,
    int HiddenGameProb,
    ImmutableArray<Client110CardLotteryMission> Missions,
    ImmutableArray<Client110CardLotteryCardSet> CardSets)
{
    public const int ProbabilityDenominator = 100_000;
    public const string MailSender = "瑞兔送福";
    public const string MailTitle = "瑞兔送福";
    public const string MailBody = "恭喜！\n获得了以下奖励。";
    public string ResourceHash { get; init; } = "";
    public int NormalTicketCount { get; init; } = 1;
    public bool SupportsRabbitEvent => HiddenTicket is not null && NormalTicketCount == 1
        && Missions.Length == 2 && Missions.All(mission => mission.RepeatCount == 1);
}

public sealed record Client110CardLotteryState
{
    public static Client110CardLotteryState Empty { get; } = new();

    public int GameType { get; init; }
    public int GameState { get; init; }
    public ImmutableArray<int> DeckCardTypes { get; init; } = [0, 0, 0, 0, 0, 0];
    public ImmutableArray<int> OpenedSlots { get; init; } = [0, 0, 0, 0, 0, 0];
    public int PendingTargetCard1 { get; init; }
    public int PendingTargetCard2 { get; init; }
    public ImmutableArray<byte> CardSetUsedCounts { get; init; } = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    public byte Mission0Points { get; init; }
    public bool Mission0Claimed { get; init; }
    public byte Mission1Points { get; init; }
    public bool Mission1Claimed { get; init; }
    public int CurrentCardSetIndex { get; init; }
    public bool HiddenRewardTriggered { get; init; }
    public long OperationSequence { get; init; }

    public Client110CardLotteryState Normalize()
    {
        var deck = DeckCardTypes.IsDefault || DeckCardTypes.Length != 6
            ? [0, 0, 0, 0, 0, 0]
            : DeckCardTypes;
        var opened = OpenedSlots.IsDefault || OpenedSlots.Length != 6
            ? [0, 0, 0, 0, 0, 0]
            : OpenedSlots;
        var counts = CardSetUsedCounts.IsDefault || CardSetUsedCounts.Length != 14
            ? [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
            : CardSetUsedCounts;
        return this with
        {
            DeckCardTypes = deck,
            OpenedSlots = opened,
            CardSetUsedCounts = counts
        };
    }
}

public sealed record Client110CardLotteryCommand(ushort Sequence, int Action, int Param) : SessionCommand
{
    public const int ProjectAction = -1;
}

public sealed record Client110CardLotteryPlan(
    Client110CardLotteryCommand Request,
    Client110CardLotteryState? Previous,
    Client110CardLotteryState Next,
    LocalCharacter Character,
    LocalAssetsSnapshot Assets,
    long AtSeconds,
    ImmutableArray<uint> Rolls,
    bool MailDelivered);

public interface IClient110CardLotteryStore
{
    Task<Client110CardLotteryState?> ReadClient110CardLotteryAsync(LocalAccountSnapshot account, CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110CardLotteryAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,
        Client110CardLotteryPlan plan,
        CancellationToken token);
}

public sealed record Client110CardLotteryOutcome(
    bool Accepted,
    Client110CardLotteryState State,
    int Action,
    int Param,
    string? Reason = null,
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? Before = null,
    LocalAssetsSnapshot? Assets = null,
    bool MailDelivered = false) : IModuleOutcome
{
    public string Status => Accepted ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Account is not null && Assets is not null ? [Account, Assets] : [];
}

public static class Client110CardLotteryRules
{
    private static readonly (Client110CardLotteryCardType Card1, Client110CardLotteryCardType Card2)[] HiddenMissPairs =
    [
        (Client110CardLotteryCardType.Gold3, Client110CardLotteryCardType.Gold1), // 3 + 1 = 4只黄金兔
        (Client110CardLotteryCardType.Gold2, Client110CardLotteryCardType.Gold1), // 2 + 1 = 3只黄金兔
        (Client110CardLotteryCardType.Gold1, Client110CardLotteryCardType.Gold2), // 1 + 2 = 3只黄金兔
        (Client110CardLotteryCardType.Gold1, Client110CardLotteryCardType.Gold3)  // 1 + 3 = 4只黄金兔
    ];

    public static bool CanInteract(LocalAccountSnapshot account, SessionSnapshot context)
        => Client110ReturnRules.CanInteract(account, context);

    public static bool SameState(Client110CardLotteryState? a, Client110CardLotteryState? b)
    {
        var left = (a ?? Client110CardLotteryState.Empty).Normalize();
        var right = (b ?? Client110CardLotteryState.Empty).Normalize();
        return left.GameType == right.GameType
            && left.GameState == right.GameState
            && left.PendingTargetCard1 == right.PendingTargetCard1
            && left.PendingTargetCard2 == right.PendingTargetCard2
            && left.Mission0Points == right.Mission0Points
            && left.Mission0Claimed == right.Mission0Claimed
            && left.Mission1Points == right.Mission1Points
            && left.Mission1Claimed == right.Mission1Claimed
            && left.CurrentCardSetIndex == right.CurrentCardSetIndex
            && left.HiddenRewardTriggered == right.HiddenRewardTriggered
            && left.OperationSequence == right.OperationSequence
            && left.DeckCardTypes.SequenceEqual(right.DeckCardTypes)
            && left.OpenedSlots.SequenceEqual(right.OpenedSlots)
            && left.CardSetUsedCounts.SequenceEqual(right.CardSetUsedCounts);
    }

    public static Client110CardLotteryPlan Plan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        Client110CardLotteryState? previous,
        Client110CardLotteryCommand request,
        SessionSnapshot context,
        Client110CardLotteryCatalog catalog,
        long nowSeconds,
        Func<uint, uint>? random = null)
    {
        // The two-ticket 2023 account state and reward proof do not represent the 2024 treasure hunt.
        if (!catalog.SupportsRabbitEvent || catalog.HiddenTicket is not { } hiddenTicket)
            throw new InvalidDataException("Card lottery rules are incompatible with the 2023 event");
        if (!before.Current(account))
            throw new LocalEntryLeaseException();
        LocalAssetsRules.Validate(before, account);
        if (!CanInteract(account, context) || account.Selected is not { } character)
            throw new InvalidDataException("Card lottery requires a ready town character");
        if (nowSeconds <= 0)
            throw new InvalidDataException("Invalid card lottery timestamp");

        var state = (previous ?? Client110CardLotteryState.Empty).Normalize();
        if (request.Action == Client110CardLotteryCommand.ProjectAction)
        {
            return new Client110CardLotteryPlan(request, previous, state, character, before, nowSeconds, [], false);
        }

        var recordedRolls = ImmutableArray.CreateBuilder<uint>();
        uint Pick(uint bound)
        {
            if (bound == 0)
                throw new InvalidDataException("Card lottery random bound must be positive");
            uint value = (random ?? (max => (uint)RandomNumberGenerator.GetInt32(checked((int)max))))(bound);
            if (value >= bound)
                throw new InvalidDataException("Card lottery random roll exceeds bound");
            recordedRolls.Add(value);
            return value;
        }

        ImmutableArray<LocalAssetDebit> debits = [];
        Client110CardLotteryRewardSpec? mailReward = null;
        long nextSeq = checked(state.OperationSequence + 1);
        Client110CardLotteryState next;

        switch (request.Action)
        {
            case 0: // 开始寻兔 (0=普通寻兔, 1=黄金寻兔)
            {
                if (state.GameState != 0)
                    throw new InvalidDataException("Card lottery round is already in progress");
                if (request.Param == 0)
                {
                    var availableSets = catalog.CardSets
                        .Where(s => state.CardSetUsedCounts[s.Index] < s.MaxCount)
                        .OrderBy(s => s.Index)
                        .ToArray();
                    if (availableSets.Length == 0)
                        throw new InvalidDataException("All card lottery sets are exhausted; reset required");

                    var source = FindTicketSource(before, catalog.NormalTicket, nowSeconds);
                    debits = [new LocalAssetDebit(source.InstanceId, 1, source)];

                    uint totalWeight = 0;
                    foreach (var s in availableSets)
                        totalWeight = checked(totalWeight + (uint)s.Prob);
                    uint setRoll = Pick(totalWeight);
                    var pickedSet = availableSets[^1];
                    uint cursor = setRoll;
                    foreach (var s in availableSets)
                    {
                        if (cursor < (uint)s.Prob)
                        {
                            pickedSet = s;
                            break;
                        }
                        cursor -= (uint)s.Prob;
                    }

                    bool hiddenTriggered = Pick(Client110CardLotteryCatalog.ProbabilityDenominator) < (uint)catalog.HiddenGameProb;
                    bool swapOrder = pickedSet.Card1 != pickedSet.Card2 && Pick(2) == 1;
                    int firstTarget = (int)(swapOrder ? pickedSet.Card2 : pickedSet.Card1);
                    int secondTarget = (int)(swapOrder ? pickedSet.Card1 : pickedSet.Card2);

                    next = state with
                    {
                        GameType = 0,
                        GameState = 1,
                        DeckCardTypes = [0, 0, 0, 0, 0, 0],
                        OpenedSlots = [0, 0, 0, 0, 0, 0],
                        PendingTargetCard1 = firstTarget,
                        PendingTargetCard2 = secondTarget,
                        CurrentCardSetIndex = pickedSet.Index,
                        HiddenRewardTriggered = hiddenTriggered,
                        OperationSequence = nextSeq
                    };
                }
                else if (request.Param == 1)
                {
                    var specialMission = catalog.Missions[1];
                    if (state.Mission1Points >= specialMission.TargetPoint)
                        throw new InvalidDataException("Hidden card lottery special reward has already been achieved");

                    var source = FindTicketSource(before, hiddenTicket, nowSeconds);
                    debits = [new LocalAssetDebit(source.InstanceId, 1, source)];

                    bool hitSpecial = Pick(Client110CardLotteryCatalog.ProbabilityDenominator) < (uint)catalog.HiddenGameProb;
                    int card1;
                    int card2;
                    int setIndex;
                    if (hitSpecial)
                    {
                        bool swap = catalog.SpecialSet.Card1 != catalog.SpecialSet.Card2 && Pick(2) == 1;
                        card1 = (int)(swap ? catalog.SpecialSet.Card2 : catalog.SpecialSet.Card1);
                        card2 = (int)(swap ? catalog.SpecialSet.Card1 : catalog.SpecialSet.Card2);
                        setIndex = catalog.SpecialCardSetIndex;
                    }
                    else
                    {
                        var pair = HiddenMissPairs[Pick((uint)HiddenMissPairs.Length)];
                        card1 = (int)pair.Card1;
                        card2 = (int)pair.Card2;
                        // 0x7027df requires a non-null cardSet lookup so 0x702888 displays the gameType==1 miss popup.
                        setIndex = 0;
                    }

                    next = state with
                    {
                        GameType = 1,
                        GameState = 1,
                        DeckCardTypes = [0, 0, 0, 0, 0, 0],
                        OpenedSlots = [0, 0, 0, 0, 0, 0],
                        PendingTargetCard1 = card1,
                        PendingTargetCard2 = card2,
                        CurrentCardSetIndex = setIndex,
                        HiddenRewardTriggered = false,
                        OperationSequence = nextSeq
                    };
                }
                else
                {
                    throw new InvalidDataException("Unsupported card lottery game type");
                }
                break;
            }

            case 1: // 翻开指定槽位卡片
            {
                if (state.GameState != 1)
                    throw new InvalidDataException("Card lottery is not in an active flipping round");
                int maxSlots = state.GameType == 1 ? 4 : 6;
                if (request.Param < 0 || request.Param >= maxSlots)
                    throw new InvalidDataException("Card slot index is out of range");
                if (state.OpenedSlots[request.Param] != 0)
                    throw new InvalidDataException("Card slot is already opened");

                int jokersOpened = 0;
                int targetsOpened = 0;
                for (int i = 0; i < maxSlots; i++)
                {
                    if (state.OpenedSlots[i] == 0)
                        continue;
                    if (state.DeckCardTypes[i] == (int)Client110CardLotteryCardType.Joker)
                        jokersOpened++;
                    else
                        targetsOpened++;
                }

                int jokerProb;
                int jokerMax;
                Client110CardLotteryRewardSpec jokerReward;
                Client110CardLotteryCardSet? normalSet = null;
                if (state.GameType == 0)
                {
                    if (state.CurrentCardSetIndex < 0 || state.CurrentCardSetIndex >= catalog.CardSets.Length)
                        throw new InvalidDataException("Active normal card set index is invalid");
                    normalSet = catalog.CardSets[state.CurrentCardSetIndex];
                    jokerProb = normalSet.JokerProb;
                    jokerMax = Math.Min(normalSet.JokerMaxCount, maxSlots - 2);
                    jokerReward = normalSet.JokerReward;
                }
                else
                {
                    jokerProb = catalog.SpecialSet.JokerProb;
                    jokerMax = Math.Min(catalog.SpecialSet.JokerMaxCount, maxSlots - 2);
                    jokerReward = catalog.SpecialSet.JokerReward;
                }

                bool rollJoker = jokersOpened < jokerMax
                    && Pick(Client110CardLotteryCatalog.ProbabilityDenominator) < (uint)jokerProb;

                var deck = state.DeckCardTypes.ToBuilder();
                var opened = state.OpenedSlots.ToBuilder();
                opened[request.Param] = 1;

                if (rollJoker)
                {
                    deck[request.Param] = (int)Client110CardLotteryCardType.Joker;
                    mailReward = jokerReward;
                    next = state with
                    {
                        DeckCardTypes = deck.ToImmutable(),
                        OpenedSlots = opened.ToImmutable(),
                        OperationSequence = nextSeq
                    };
                }
                else if (targetsOpened == 0)
                {
                    int card1 = state.PendingTargetCard1 > 0
                        ? state.PendingTargetCard1
                        : (int)(normalSet?.Card1 ?? Client110CardLotteryCardType.Gold3);
                    deck[request.Param] = card1;
                    next = state with
                    {
                        DeckCardTypes = deck.ToImmutable(),
                        OpenedSlots = opened.ToImmutable(),
                        OperationSequence = nextSeq
                    };
                }
                else
                {
                    int card2 = state.PendingTargetCard2 > 0
                        ? state.PendingTargetCard2
                        : (int)(normalSet?.Card2 ?? Client110CardLotteryCardType.Gold1);
                    deck[request.Param] = card2;

                    byte nextMission0 = (byte)Math.Min(catalog.Missions[0].TargetPoint, state.Mission0Points + 1);
                    byte nextMission1 = state.Mission1Points;
                    var usedCounts = state.CardSetUsedCounts;

                    if (state.GameType == 0)
                    {
                        var set = normalSet!;
                        var countsBuilder = usedCounts.ToBuilder();
                        countsBuilder[set.Index] = (byte)Math.Min(set.MaxCount, countsBuilder[set.Index] + 1);
                        usedCounts = countsBuilder.ToImmutable();
                        mailReward = state.HiddenRewardTriggered ? set.HiddenReward : set.Reward;
                    }
                    else if (state.CurrentCardSetIndex == catalog.SpecialCardSetIndex)
                    {
                        nextMission1 = (byte)Math.Min(catalog.Missions[1].TargetPoint, state.Mission1Points + 1);
                    }

                    next = state with
                    {
                        GameState = 2,
                        DeckCardTypes = deck.ToImmutable(),
                        OpenedSlots = opened.ToImmutable(),
                        CardSetUsedCounts = usedCounts,
                        Mission0Points = nextMission0,
                        Mission1Points = nextMission1,
                        OperationSequence = nextSeq
                    };
                }
                break;
            }

            case 2: // 领取底部累计/特别任务奖励
            {
                if (request.Param == 0)
                {
                    var m0 = catalog.Missions[0];
                    if (state.Mission0Points < m0.TargetPoint || state.Mission0Claimed)
                        throw new InvalidDataException("Bonus mission reward is not ready or already claimed");
                    mailReward = m0.Reward;
                    next = state with { Mission0Claimed = true, OperationSequence = nextSeq };
                }
                else if (request.Param == 1)
                {
                    var m1 = catalog.Missions[1];
                    if (state.Mission1Points < m1.TargetPoint || state.Mission1Claimed)
                        throw new InvalidDataException("Special mission reward is not ready or already claimed");
                    mailReward = m1.Reward;
                    next = state with { Mission1Claimed = true, OperationSequence = nextSeq };
                }
                else
                {
                    throw new InvalidDataException("Unsupported card lottery mission index");
                }
                break;
            }

            case 3: // 抽满 14 组卡池后重置
            {
                if (request.Param != 0 || state.GameState != 0)
                    throw new InvalidDataException("Card lottery reset requires idle state");
                for (int i = 0; i < catalog.CardSets.Length; i++)
                {
                    if (state.CardSetUsedCounts[i] < catalog.CardSets[i].MaxCount)
                        throw new InvalidDataException("Cannot reset card lottery before all 14 sets are exhausted");
                }

                next = state with
                {
                    CardSetUsedCounts = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                    OperationSequence = nextSeq
                };
                break;
            }

            case 4: // 确认结算弹窗，回到待开始状态
            {
                if (state.GameState != 2)
                    throw new InvalidDataException("Card lottery result confirmation requires settled state");
                next = state with
                {
                    GameState = 0,
                    DeckCardTypes = [0, 0, 0, 0, 0, 0],
                    OpenedSlots = [0, 0, 0, 0, 0, 0],
                    PendingTargetCard1 = 0,
                    PendingTargetCard2 = 0,
                    CurrentCardSetIndex = 0,
                    HiddenRewardTriggered = false,
                    OperationSequence = nextSeq
                };
                break;
            }

            default:
                throw new InvalidDataException($"Unsupported card lottery action '{request.Action}'");
        }

        var nextCharacter = character;
        LocalRewardReceipt? receipt = null;
        bool mailDelivered = false;
        var now = DateTimeOffset.FromUnixTimeSeconds(nowSeconds);

        if (mailReward is not null)
        {
            var grant = LocalGiftBoxRules.Grant(mailReward.Template, mailReward.Count, now);
            string deliveryKey = $"card-lottery:{account.Account}:{nextSeq}";
            var draft = new LocalSystemMailDraft(
                Client110CardLotteryCatalog.MailSender,
                Client110CardLotteryCatalog.MailTitle,
                Client110CardLotteryCatalog.MailBody,
                0,
                [grant]);
            var delivery = LocalMailboxRules.Deliver(
                character.Id,
                character.Gameplay.Mailbox,
                deliveryKey,
                draft,
                checked((uint)nowSeconds));
            nextCharacter = character with
            {
                Gameplay = character.Gameplay with { Mailbox = delivery.Next }
            };
            receipt = new LocalRewardReceipt(
                deliveryKey,
                $"action={request.Action},param={request.Param}",
                $"mail={delivery.MailId},item={mailReward.Template.TemplateId},count={mailReward.Count}")
            {
                NoAssetGrants = true
            };
            mailDelivered = delivery.Created;
        }

        var nextAssets = debits.IsEmpty && receipt is null
            ? before
            : LocalAssetMutations.PlanChange(account, before, debits, [], new(), receipt, nextCharacter);

        return new Client110CardLotteryPlan(
            request,
            previous,
            next,
            nextCharacter,
            nextAssets,
            nowSeconds,
            recordedRolls.ToImmutable(),
            mailDelivered);
    }

    public static void ValidatePlan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        Client110CardLotteryState? actual,
        Client110CardLotteryPlan plan,
        Client110CardLotteryCatalog catalog)
    {
        if (!SameState(actual, plan.Previous))
            throw new LocalEntryLeaseException();
        var queue = new Queue<uint>(plan.Rolls);
        var modules = ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), account)
            .Add(typeof(LocalAssetsSnapshot), before);
        var expected = Plan(
            account,
            before,
            actual,
            plan.Request,
            new SessionSnapshot(true, 1, "ValidatePlan", modules),
            catalog,
            plan.AtSeconds,
            bound =>
            {
                if (queue.Count == 0)
                    throw new InvalidDataException("Card lottery replay exhausted frozen random rolls");
                uint v = queue.Dequeue();
                if (v >= bound)
                    throw new InvalidDataException("Card lottery replay roll out of bound");
                return v;
            });

        if (queue.Count != 0
            || !SameState(expected.Next, plan.Next)
            || !LocalItemRules.SameAssets(expected.Assets, plan.Assets)
            || !LocalAssetsRules.SameAccountFacts(
                account with { Characters = [expected.Character], Selected = expected.Character },
                account with { Characters = [plan.Character], Selected = plan.Character }))
        {
            throw new InvalidDataException("Card lottery prepared proof differs from its validated operation");
        }
    }

    private static LocalItemAsset FindTicketSource(LocalAssetsSnapshot before, LocalItemTemplate ticket, long nowSeconds)
    {
        var all = LocalItemRules.All(before);
        return all.Where(row => row.Location == LocalItemRules.CommonInventoryLocation
                && row.Template.TemplateId == ticket.TemplateId
                && row.Count >= 1
                && !row.Attributes.Locked
                && !LocalFixedExpirationPolicy.IsExpired(row, nowSeconds))
            .OrderBy(row => row.Slot)
            .FirstOrDefault()
            ?? all.Where(row => row.Location == 0
                && row.Template.TemplateId == ticket.TemplateId
                && row.Count >= 1
                && !row.Attributes.Locked
                && !LocalFixedExpirationPolicy.IsExpired(row, nowSeconds))
            .OrderBy(row => row.Slot)
            .FirstOrDefault()
            ?? throw new InvalidDataException($"Card lottery requires an unlocked ticket '{ticket.TemplateId}'");
    }
}

public sealed class Client110CardLotteryExecutor(
    ILocalAssetsStore assets,
    IClient110CardLotteryStore lotteryStore,
    Client110CardLotteryCatalog catalog,
    ICommandExecutor inner,
    TimeProvider? clock = null,
    Func<uint, uint>? random = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110CardLotteryCommand request)
            return await inner.ExecuteAsync(command, context, token);

        long now = Math.Max(1L, (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds());
        CommandEffect Result(bool accepted, Client110CardLotteryState? state, string? reason = null)
            => new("Client110CardLottery", new Client110CardLotteryOutcome(
                accepted,
                (state ?? Client110CardLotteryState.Empty).Normalize(),
                request.Action,
                request.Param,
                reason));

        var account = context.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || !LocalEntryRules.Owns(account, context.SessionId))
            return Result(false, null, "Card lottery account lease is not current");
        if (!Client110CardLotteryRules.CanInteract(account, context.Snapshot) || account.Selected is null)
            return Result(false, null, "Card lottery requires a ready town character");

        Client110CardLotteryState? previous = null;
        try
        {
            previous = await lotteryStore.ReadClient110CardLotteryAsync(account, token);
            if (request.Action == Client110CardLotteryCommand.ProjectAction)
                return Result(true, previous);

            var published = context.Snapshot.Get<LocalAssetsSnapshot>();
            var before = await assets.ReadAssetsAsync(account, published?.BelongsTo(account) == true ? published : null, token);
            var plan = Client110CardLotteryRules.Plan(account, before, previous, request, context.Snapshot, catalog, now, random);
            var write = await lotteryStore.PrepareClient110CardLotteryAsync(account, before, plan, token);
            try
            {
                if (write.ProposedAssets.Revision == before.Revision)
                    LocalPreparedGameplayProof.Validate(write, account, before, plan.Character, plan.Assets);
                else
                    LocalCommerceExecutor.ValidatePrepared(account, before, plan.Character, plan.Assets, write.ProposedAccount, write.ProposedAssets);
                return new("Client110CardLottery", Prepared: new LocalDungeonPreparedEffect(
                    write,
                    new("Client110CardLottery", new Client110CardLotteryOutcome(
                        true,
                        plan.Next,
                        request.Action,
                        request.Param,
                        Account: write.ProposedAccount,
                        Before: before,
                        Assets: write.ProposedAssets,
                        MailDelivered: plan.MailDelivered)),
                    Result(false, previous, "Card lottery transaction rolled back")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException) { return Result(false, previous, "Card lottery account lease changed"); }
        catch (LocalEntryPersistenceException ex) { return Result(false, previous, ex.Phase); }
        catch (InvalidDataException ex) { return Result(false, previous, ex.Message); }
        catch (OverflowException) { return Result(false, previous, "Card lottery value overflow"); }
    }
}
