using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 高级地下城结算翻牌运行时上下文（强化入场券 / 机械七战神击破领主数 / 白云溪谷任务 / 暮色博尔特脚本自毁补偿）。
/// </summary>
public readonly record struct Client110AdvancedClearCardContext(
    bool UsedEnhancedTicket = false,
    uint MeisterClearedBossCount = 0,
    bool WcvMissionCompleted = false,
    bool NoblesseVoltScriptedKill = false,
    uint NoblesseClearedLordCount = 4);

public static partial class Client110AdvancedDungeonModule
{
    private static volatile Func<uint, uint, Guid, Client110AdvancedClearCardContext>? _activeClearCardContextResolver;

    internal static Client110AdvancedClearCardContext ResolveClearCardContext(uint charId, uint dungeonId, Guid partyGeneration = default)
        => _activeClearCardContextResolver is { } resolver ? resolver(charId, dungeonId, partyGeneration) : default;

    private static byte ResolvePartyDifficulty(MeisterScope scope)
    {
        if (scope.Roster is { Settings: var settings })
        {
            if (settings.Difficulty <= 2)
                return settings.Difficulty;
            if (settings.SemiRaidMode <= 2)
                return (byte)settings.SemiRaidMode;
        }
        return 0;
    }

    private sealed class AdvancedManagedEntry(RouteContext context, ushort sequence)
    {
        public RouteContext Context { get; } = context;
        public ushort Sequence { get; } = sequence;
        public List<byte[]> Frames { get; } = [];
        public LocalDungeonState? Selected { get; set; }
        public LocalDungeonOutcome? Entered { get; set; }
        public bool PublicationAttempted { get; set; }

        public bool IsCurrentRun()
            => Context.Session.Snapshot.Active
                && Entered is { Run.RunId: var runId }
                && runId != Guid.Empty
                && Context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready } live
                && live.RunId == runId;
    }

    private static bool IsAdvancedManagedRosterCurrent(RuntimeState runtime, MeisterScope scope, RouteContext leader)
    {
        if (!leader.Session.Snapshot.Active || scope.OnlineMembers.Any(m => !m.Peer.Session.Snapshot.Active))
            return false;

        if (runtime.Parties is null)
            return scope.Roster is null;

        var identity = LocalPartyModule.CaptureScope(leader.Session, leader.ChannelId, ready: false);
        var current = identity is null ? null : runtime.Parties.For(identity);
        return scope.Roster is null
            ? current is null
            : current is not null
                && current.Generation == scope.Roster.Generation
                && current.Version == scope.Roster.Version
                && current.Leader == leader.Session.Id
                && current.Members.Length == scope.OnlineMembers.Count
                && current.Members.All(member => member.Identity.IsCurrent(ready: false));
    }

    private static (RouteContext? Leader, MeisterScope? Scope) ResolveAdvancedCountdownScope(
        MeisterScope initialScope,
        RouteContext initialLeader,
        RuntimeState runtime)
    {
        if (!initialLeader.Session.Snapshot.Active)
            return (null, null);
        uint charId = ResolveCharacterId(initialLeader);
        if (charId == 0)
            return (null, null);
        var liveScope = runtime.ResolveMeisterScope(initialLeader, charId);
        if (!ReferenceEquals(liveScope.State, initialScope.State))
            return (null, null);
        if (initialScope.Roster is not null
            && (liveScope.Roster is null || liveScope.Roster.Generation != initialScope.Roster.Generation))
            return (null, null);
        return (initialLeader, liveScope);
    }

    private static void ScheduleAdvancedStartCountdown(
        MeisterScope initialScope,
        RouteContext leaderContext,
        Guid expectedRunToken,
        ActiveKind expectedKind,
        uint targetDungeonId,
        byte difficulty,
        ushort infoNoticeOpcode,
        Func<CharacterState, uint, byte[]> buildState2Notice,
        Action<CharacterState, uint> markState2Locked,
        RuntimeState runtime)
    {
        var state = initialScope.State;
        CancellationTokenSource source;
        CancellationToken ct;
        lock (state.SyncRoot)
        {
            if (state.Active != expectedKind || state.ActiveStartToken != expectedRunToken)
                return;

            state.CancelStartCountdownLocked();
            source = new CancellationTokenSource();
            ct = source.Token;
            state.StartCountdownCts = source;
        }

        _ = Task.Run(async () =>
        {
            RouteContext? activeLeader = null;
            MeisterScope? scope = null;
            bool enteredDungeon = false;
            try
            {
                await Task.Delay(runtime.StartCountdownMs, ct).ConfigureAwait(false);
                (activeLeader, scope) = ResolveAdvancedCountdownScope(initialScope, leaderContext, runtime);
                if (activeLeader is null || scope is null)
                    return;

                bool IsCurrent()
                {
                    lock (state.SyncRoot)
                        return state.Active == expectedKind && state.ActiveStartToken == expectedRunToken;
                }

                uint enterNow = runtime.NowUnix();
                byte[] state2Notice;
                lock (state.SyncRoot)
                {
                    if (!IsCurrent())
                        return;
                    markState2Locked(state, enterNow);
                    state2Notice = buildState2Notice(state, enterNow);
                }

                void PrepareFrames(AdvancedManagedEntry entry)
                {
                    entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, infoNoticeOpcode, 0, state2Notice));
                }

                var failure = await TryEnterAdvancedDungeonForPartyAsync(
                    runtime, scope, activeLeader, targetDungeonId, difficulty, IsCurrent, PrepareFrames, ct).ConfigureAwait(false);
                if (failure is null)
                {
                    enteredDungeon = true;
                    await activeLeader.RecordResultAsync("Client110AdvancedCountdownAutoEntered",
                        $"kind={expectedKind}; dungeon={targetDungeonId}; diff={difficulty}; members={scope.OnlineMembers.Count}").ConfigureAwait(false);
                }
                else if (IsCurrent())
                {
                    // 自动进图失败时平稳下发 state=2，确保客户端解除准备态锁移动，仍可点击 NPC「继续」手动进图
                    await BroadcastNoticesAsync(scope, activeLeader, 0, [(infoNoticeOpcode, state2Notice)], CancellationToken.None).ConfigureAwait(false);
                    await activeLeader.RecordResultAsync("Client110AdvancedCountdownAutoEntryFallback",
                        $"kind={expectedKind}; dungeon={targetDungeonId}; reason={failure}").ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (activeLeader is not null)
                {
                    try
                    {
                        await activeLeader.RecordResultAsync("Client110AdvancedCountdownError", ex.Message).ConfigureAwait(false);
                    }
                    catch { }
                }
            }
            finally
            {
                lock (state.SyncRoot)
                {
                    if (ReferenceEquals(state.StartCountdownCts, source))
                        state.StartCountdownCts = null;
                }
                source.Dispose();
                _ = enteredDungeon;
            }
        });
    }

    private static async ValueTask<string?> TryEnterAdvancedDungeonForPartyAsync(
        RuntimeState runtime,
        MeisterScope scope,
        RouteContext leaderContext,
        uint targetDungeon,
        byte difficulty,
        Func<bool> attemptIsCurrent,
        Action<AdvancedManagedEntry>? prepareFrames,
        CancellationToken token)
    {
        if (!IsAdvancedManagedRosterCurrent(runtime, scope, leaderContext))
            return "Party roster changed or a member is offline";

        if (scope.IsMultiMemberParty && (runtime.PartyDungeons is not null || targetDungeon is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId))
        {
            bool unknownForest = targetDungeon is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId;
            var identity = LocalPartyModule.CaptureScope(leaderContext.Session, leaderContext.ChannelId, ready: false);
            if (runtime.PartyDungeons is not { } shared || identity is null)
                return unknownForest ? "Unknown Forest shared admission unavailable" : "Shared party dungeon admission unavailable";

            foreach (var member in scope.OnlineMembers)
            {
                if (!member.Peer.Session.Snapshot.Active)
                    return "Party member went offline during admission";
                var recoveryFrames = new List<byte[]>();
                var recoveryCapture = Client110DungeonModule.WithBridgeFlag(member.Peer) with
                {
                    SendAsync = (frame, _) =>
                    {
                        recoveryFrames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };
                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                    recoveryCapture, 0, quests: null, token, triggerLabel: "Advanced shared entry");
                if (recoveryFrames.Count > 0)
                {
                    if (member.Peer.Session == leaderContext.Session)
                    {
                        foreach (var frame in recoveryFrames)
                            await member.Peer.SendAsync(frame, token);
                    }
                    else if (!member.Peer.TrySendBatchChunked(recoveryFrames, () => member.Peer.Session.Snapshot.Active))
                    {
                        return "Party member town recovery frames could not be queued";
                    }
                }
            }

            var selected = await shared.ExecuteAsync(identity, new LocalDungeonSelectCommand(targetDungeon), token);
            if (!selected.Accepted)
                return selected.Reason ?? "Shared advanced dungeon selection rejected";
            if (!attemptIsCurrent() || !IsAdvancedManagedRosterCurrent(runtime, scope, leaderContext))
            {
                await shared.ExecuteAsync(identity, new LocalDungeonSelectionReturnCommand(), CancellationToken.None);
                return "Party roster changed during selection";
            }

            var entered = await shared.ExecuteAsync(identity, new LocalDungeonEnterCommand(targetDungeon, true, 0) { Difficulty = difficulty }, token);
            if (!entered.Accepted)
            {
                await shared.ExecuteAsync(identity, new LocalDungeonSelectionReturnCommand(), CancellationToken.None);
                return entered.Reason ?? "Shared advanced dungeon entry rejected";
            }

            foreach (var projection in entered.Members)
            {
                var member = scope.OnlineMembers.Single(m => m.Peer.Session == projection.Identity.Session);
                var outcome = (LocalDungeonOutcome)projection.Outcome;
                var entry = new AdvancedManagedEntry(member.Peer, 0) { Entered = outcome };
                prepareFrames?.Invoke(entry);
                var capture = Client110DungeonModule.WithBridgeFlag(member.Peer) with
                {
                    SendAsync = (frame, _) =>
                    {
                        entry.Frames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };
                if (!unknownForest)
                {
                    foreach (var peerMember in scope.OnlineMembers)
                    {
                        if (peerMember.Peer.Session == member.Peer.Session)
                            continue;
                        var peerChar = peerMember.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if (peerChar is null)
                            continue;
                        var peerView = LocalEntryModule.View(peerChar);
                        entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, 0,
                            LocalActorProjection.Client110Mode0(capture, peerMember.Peer.Session.Snapshot, peerView)));
                        entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, 0,
                            LocalActorProjection.Client110PeerMode1(capture, peerMember.Peer.Session.Snapshot, peerMember.Peer.Session.Id, peerView)));
                    }
                    foreach (var peerMember in scope.OnlineMembers)
                    {
                        var memberChar = peerMember.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if (memberChar is not null)
                            entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 3, 0, LocalDungeonPackets.State(memberChar.Id)));
                    }
                }
                entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 26, 0, LocalPartyP2pPackets.Host(scope.LeaderSlot, unknownForest)));
                entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 27, 0, Client110DungeonPackets.EmptyN27()));
                await Client110DungeonModule.SendEntryCoreAsync(outcome, capture, 0, false, token, recipientSlot: null);
                if (!unknownForest)
                {
                    foreach (var peerMember in scope.OnlineMembers)
                    {
                        var memberChar = peerMember.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if (memberChar is not null)
                            entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 3, 0, LocalDungeonPackets.State(memberChar.Id)));
                    }
                }
                if (!await PublishAdvancedManagedEntryAsync(entry, token))
                    return "Shared advanced dungeon entry delivery failed";
            }
            leaderContext.ScheduleSharedDungeonLoading?.Invoke(leaderContext, entered.Members[0].Outcome is LocalDungeonOutcome first ? first.Run.RunId : Guid.Empty);
            return null;
        }

        var entries = new List<AdvancedManagedEntry>(scope.OnlineMembers.Count) { new(leaderContext, 0) };
        foreach (var member in scope.OnlineMembers)
        {
            if (member.Peer.Session != leaderContext.Session)
            {
                if (member.Peer.TrySendBatch is null)
                    return "Party member has no entry delivery channel";
                entries.Add(new(member.Peer, 0));
            }
        }

        if (entries.Any(entry => entry.Context.Session.Snapshot.Get<LocalDungeonState>() is
            { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }))
            return "A party member already has an active dungeon";

        LocalDungeonPlanningIdentity? sharedIdentity = null;
        bool published = false;
        try
        {
            foreach (var entry in entries)
            {
                if (!attemptIsCurrent() || !IsAdvancedManagedRosterCurrent(runtime, scope, leaderContext))
                    return "Party roster or attempt changed during admission";

                var capture = Client110DungeonModule.WithBridgeFlag(entry.Context) with
                {
                    SendAsync = (frame, _) =>
                    {
                        entry.Frames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };

                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                    capture, entry.Sequence, quests: null, token, triggerLabel: "Advanced managed entry");

                if (entry.Frames.Count > 0)
                {
                    if (entry.Context.Session == leaderContext.Session)
                    {
                        foreach (var frame in entry.Frames)
                            await entry.Context.SendAsync(frame, token);
                    }
                    else if (!entry.Context.TrySendBatchChunked(entry.Frames, () => entry.Context.Session.Snapshot.Active))
                    {
                        return "Party member town recovery frames could not be queued";
                    }
                    entry.Frames.Clear();
                }

                token.ThrowIfCancellationRequested();
                var beforeSelect = entry.Context.Session.Snapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty;
                if (beforeSelect.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                    return "A party member entered another dungeon during admission";

                var select = await entry.Context.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(targetDungeon)
                    {
                        DirectMoveReplaceActive = true,
                        ExpectedPriorRun = beforeSelect
                    },
                    CancellationToken.None);
                if (select.Outcome is not LocalDungeonOutcome { Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged } selection)
                    return $"Character {entry.Context.Session.Id} selection rejected: {select.Outcome?.Status}";

                if (selection.Result == LocalDungeonStatus.SelectorOpened)
                    entry.Selected = selection.Run;
                token.ThrowIfCancellationRequested();

                var admit = await entry.Context.Session.SubmitAsync(
                    new LocalDungeonEnterCommand(targetDungeon, NormalOptions: true, QuestHint: 0)
                    {
                        Difficulty = difficulty,
                        DirectMoveReplaceActive = true,
                        ExpectedPriorRun = selection.Run,
                        SharedIdentity = sharedIdentity,
                        ActorFirstAlignModulus = scope.IsMultiMemberParty ? 8 : 1,
                        ActorFirstAlignRemainder = scope.IsMultiMemberParty ? (int)(scope.LeaderSlot % 8) : 0
                    },
                    CancellationToken.None);

                if (admit.Outcome is not LocalDungeonOutcome { Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed } entered)
                    return $"Character {entry.Context.Session.Id} entry rejected: {(admit.Outcome as LocalDungeonOutcome)?.Reason ?? admit.Outcome?.Status}";

                entry.Entered = entered;
                token.ThrowIfCancellationRequested();
                var run = entered.Run;
                if (run.RunId == Guid.Empty || run.Definition?.Id != targetDungeon
                    || (sharedIdentity is { } expected && run.RunId != expected.RunId)
                    || !entry.IsCurrentRun())
                    return "Committed dungeon does not match the prepared party run";
                sharedIdentity ??= new LocalDungeonPlanningIdentity(run.RunId, run.Seed, run.ActorFirst, run.StartedAtTimestamp);
            }

            if (!attemptIsCurrent() || !IsAdvancedManagedRosterCurrent(runtime, scope, leaderContext))
                return "Party roster or attempt changed during admission";

            foreach (var entry in entries)
            {
                prepareFrames?.Invoke(entry);

                var capture = Client110DungeonModule.WithBridgeFlag(entry.Context) with
                {
                    SendAsync = (frame, _) =>
                    {
                        entry.Frames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };
                if (scope.IsMultiMemberParty)
                {
                    foreach (var member in scope.OnlineMembers)
                    {
                        if (member.Peer.Session == entry.Context.Session)
                            continue;
                        var peerChar = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if (peerChar is null)
                            continue;
                        var peerView = LocalEntryModule.View(peerChar);
                        entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, entry.Sequence,
                            LocalActorProjection.Client110Mode0(capture, member.Peer.Session.Snapshot, peerView)));
                        entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, entry.Sequence,
                            LocalActorProjection.Client110PeerMode1(capture, member.Peer.Session.Snapshot, member.Peer.Session.Id, peerView)));
                    }

                    foreach (var member in scope.OnlineMembers)
                    {
                        var memberChar = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if (memberChar is not null)
                            entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 3, entry.Sequence, LocalDungeonPackets.State(memberChar.Id)));
                    }
                }
                if (scope.Roster is not null)
                    entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 26, entry.Sequence, LocalPartyP2pPackets.Host(scope.LeaderSlot)));

                entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 27, entry.Sequence, Client110DungeonPackets.EmptyN27()));
                // 首房 N29 尾字节固定 0xFF（null），与 LocalPartyDungeonHost 首房进图、军团本托管进图一致
                // （DNF.exe 0x3fc0459 读尾字节后经 0x4a59260 取槽位角色并与 0x4a3fc70 比对；首房写物理槽位会走异房分支）。
                // 运行态切房（C45）仍由 LocalPartyDungeonHost 按物理槽位下发。
                await Client110DungeonModule.SendEntryCoreAsync(
                    entry.Entered!, capture, entry.Sequence, acknowledgeEntry: false, token, recipientSlot: null);
                if (scope.IsMultiMemberParty)
                {
                    foreach (var member in scope.OnlineMembers)
                    {
                        var memberChar = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if (memberChar is not null)
                            entry.Frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 3, entry.Sequence, LocalDungeonPackets.State(memberChar.Id)));
                    }
                }
            }

            token.ThrowIfCancellationRequested();
            bool CanPublish() => !token.IsCancellationRequested && attemptIsCurrent() && IsAdvancedManagedRosterCurrent(runtime, scope, leaderContext);
            foreach (var entry in entries.Skip(1))
            {
                entry.PublicationAttempted = true;
                if (!CanPublish() || !entry.Context.TrySendBatchChunked(entry.Frames, entry.IsCurrentRun))
                    return "Party member entry frames could not be queued";
            }

            if (!CanPublish())
                return "Party roster or attempt changed before entry delivery";

            entries[0].PublicationAttempted = true;
            if (!await PublishAdvancedManagedEntryAsync(entries[0], token))
                return "Leader entry frames could not be queued";

            published = true;
            return null;
        }
        catch (Exception ex) when ((ex is NotSupportedException or InvalidDataException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
            && entries.All(entry => entry.Context.Session.UncertainCommit is null))
        {
            return ex.Message;
        }
        finally
        {
            if (!published)
            {
                foreach (var entry in entries)
                    await RollBackAdvancedDungeonEntryAsync(entry);
            }
        }
    }

    private static async ValueTask<bool> PublishAdvancedManagedEntryAsync(AdvancedManagedEntry entry, CancellationToken token)
    {
        if (entry.Context.TrySendBatch is not null)
            return entry.Context.TrySendBatchChunked(entry.Frames, entry.IsCurrentRun);

        foreach (var frame in entry.Frames)
        {
            if (!entry.IsCurrentRun())
                return false;
            await entry.Context.SendAsync(frame, token);
        }
        return true;
    }

    private static async ValueTask RollBackAdvancedDungeonEntryAsync(AdvancedManagedEntry entry)
    {
        var context = entry.Context;
        if (!context.Session.Snapshot.Active || (entry.Selected is null && entry.Entered is null))
            return;
        try
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (entry.Entered is { } entered && run?.RunId == entered.Run.RunId
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
            {
                if (run.Phase == LocalDungeonPhase.Loading)
                {
                    await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), CancellationToken.None);
                    run = context.Session.Snapshot.Get<LocalDungeonState>();
                    if (run?.RunId != entered.Run.RunId || run.Phase != LocalDungeonPhase.Ready)
                        return;
                }
            }
            else if (run is not { Phase: LocalDungeonPhase.Selecting } || !ReferenceEquals(run, entry.Selected))
            {
                return;
            }

            await context.Session.SubmitAsync(new LocalDungeonReturnCommand(), CancellationToken.None);
        }
        catch { }
    }

}

/// <summary>
/// 五大周常高级地下城专属通关翻牌规划器：将专属材料与高词条 105 史诗装入官方 4 选 1 免费翻牌（ZeroGoldFreePolicy），
/// 通过 LocalDungeonSettlementRules.ValidateFreePlan 完整校验后随 N35 下发、C71 原子入包。
/// </summary>
public sealed class Client110AdvancedClearCardPlanner(
    ILocalItemTemplates itemTemplates,
    Client110LegionEquipmentRewardPool? equipmentPool,
    Client110AdvancedBonuses bonuses,
    Func<uint, int, byte, byte, Func<uint,uint>, Client110FlipItem[]> drawBase,
    Action<IEnumerable<uint>>? prepareItems = null,
    ILocalClient110GrowthCatalog? growth = null,
    Func<DateTimeOffset>? clock = null,
    Func<uint, uint, Client110AdvancedClearCardContext>? contextResolver = null) : IClient110AdvancedClearCardPlanner
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly object _prepareLock = new();

    public LocalDungeonCardRewardPlan? Plan(LocalDungeonState run, LocalCharacter character)
    {
        if (run.Definition is not { } def || !Client110AdvancedClearCards.SupportsClearCards(def.Id))
            return null;

        int diff = Math.Clamp((int)def.Difficulty, 0, 2);
        var ctx = contextResolver is not null
            ? contextResolver(character.Id, def.Id)
            : Client110AdvancedDungeonModule.ResolveClearCardContext(character.Id, def.Id, run.SharedPartyGeneration);
        string seedKey = $"adv-card:{def.Id}:{diff}:{character.Id}:{run.RunId:N}:{run.Seed}";
        int baseIndex = 0, bonusIndex = 0;
        uint BaseRoll(uint bound) => Client110LegionPreBakalModule.DeterministicDraw(seedKey, baseIndex++, bound);
        uint BonusRoll(uint bound) => Client110LegionPreBakalModule.DeterministicDraw($"{seedKey}:bonus", bonusIndex++, bound);
        uint Epic()
        {
            if (equipmentPool is null || ReferenceEquals(equipmentPool, Client110LegionEquipmentRewardPool.Default))
                throw new InvalidDataException("Missing PVF equipment pool for advanced rewards");
            var pool = equipmentPool.CustomEpics.IsDefaultOrEmpty ? equipmentPool.FixedEpics : equipmentPool.CustomEpics;
            if (pool.IsDefaultOrEmpty) throw new InvalidDataException("Empty PVF equipment pool");
            return pool[(int)BonusRoll((uint)pool.Length)];
        }
        var spec = drawBase(def.Id, diff, character.Job, character.Gameplay.Progression.GrowType, BaseRoll)
            .Concat(bonuses.Draw(def.Id, diff, ctx.UsedEnhancedTicket, ctx.WcvMissionCompleted,
                ctx.NoblesseVoltScriptedKill, ctx.MeisterClearedBossCount, BonusRoll, Epic)).ToArray();
        if (spec.Length == 0) throw new InvalidDataException($"Empty advanced card {def.Id}");

        var ids = spec.Select(s => s.Id).Distinct().ToArray();
        if (ids.Length > 0 && prepareItems is not null)
        {
            lock (_prepareLock)
                prepareItems(ids);
        }

        var now = _clock();
        var items = ImmutableArray.CreateBuilder<LocalDungeonPaidCardItemReward>(spec.Length);
        int eqIndex = 0;

        // 同模板材料先汇总再按堆叠上限拆分，装备逐件生成独立属性。
        foreach (var group in spec.GroupBy(item => (item.Id, item.Rule)))
        {
            var (itemId, optionRule) = group.Key;
            uint count = checked((uint)group.Sum(item => (long)item.Count));
            if (itemId == 0 || count == 0 || itemTemplates.Get(itemId) is not { } tpl || !LocalItemRules.ValidTemplate(tpl))
                throw new InvalidDataException($"Invalid advanced reward {itemId} x {count}");

            if (tpl.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
            {
                if (count > 126 - items.Count) throw new InvalidDataException("Advanced card capacity exceeded");
                for (uint q = 0; q < count; q++)
                {
                    int step = eqIndex++;
                    uint qualitySeed = Client110LegionPreBakalModule.DeterministicQualitySeed(seedKey, step);
                    int optIdx = 0;
                    ulong OptionRoll(ulong bound)
                        => bound <= 1 ? 0 : Client110LegionPreBakalModule.DeterministicDraw($"{seedKey}:opt:{step}", optIdx++, (uint)Math.Min(bound, uint.MaxValue)) % bound;
                    var grant = Client110LegionPreBakalModule.BuildDirectRewardGrant(
                        tpl, 1u, now, qualitySeed, optionLevelRule: optionRule, growth110: growth, random: OptionRoll);
                    var raw119 = grant.Raw119.IsDefault ? BuildOrdinaryRaw119(tpl, grant.Attributes) : grant.Raw119;
                    var candidate = new LocalDungeonPaidCardItemReward(tpl, grant.Attributes, raw119, ImmutableArray<byte>.Empty);
                    items.Add(candidate);
                }
            }
            else if (tpl.Kind == LocalItemKind.Stackable)
            {
                uint stackLimit = Math.Max(1u, tpl.StackLimit);
                ulong rem = count;
                while (rem > 0)
                {
                    if (items.Count >= 126) throw new InvalidDataException("Advanced card capacity exceeded");
                    uint take = (uint)Math.Min(rem, stackLimit);
                    rem -= take;
                    var grant = Client110LegionPreBakalModule.BuildDirectRewardGrant(tpl, take, now);
                    var attrs = grant.Attributes with { QualitySeed = 0, Durability = 0 };
                    var raw119 = grant.Raw119.IsDefault ? BuildOrdinaryRaw119(tpl, attrs) : grant.Raw119;
                    var candidate = new LocalDungeonPaidCardItemReward(tpl, attrs, raw119, ImmutableArray<byte>.Empty)
                    {
                        StackCount = take
                    };
                    items.Add(candidate);
                }
            }
            else throw new InvalidDataException($"Unsupported advanced reward {itemId}");
        }

        string resourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"Client110AdvancedClearCard/v1\n{def.ResourceHash}\n{seedKey}")));
        var plan = new LocalDungeonCardRewardPlan(
            LocalDungeonSettlementRules.ZeroGoldFreePolicy,
            resourceHash,
            Gold: 0u,
            items.ToImmutable());
        LocalDungeonSettlementRules.ValidateFreePlan(plan);
        return plan;
    }

    private static ImmutableArray<byte> BuildOrdinaryRaw119(LocalItemTemplate tpl, LocalItemAttributes attrs)
    {
        var raw = new byte[119];
        raw[13] = attrs.Binding;
        if (attrs.ExpiresAt is { } exp)
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56, 4), checked((int)exp));
        return ImmutableArray.Create(raw);
    }
}
