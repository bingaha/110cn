using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public enum Client110ReturnOperation
{
    Project = 0,
    ClaimWelcome = 1,
    ClaimMission = 4,
    ReportWindowOpened = 5,
    ReportChatCommand = 6,
    ReportPopup = 7,
    ReportTutorial = 9,
    ReportMission = 10,
    ClaimDaily = 11,
    ClaimAccumulated = 12,
    OpenPanel = 13
}

public sealed record Client110ReturnCommand(ushort Sequence, Client110ReturnOperation Operation, int Target) : SessionCommand;

public sealed record Client110ReturnState(long StartedAt, long EndsAt)
{
    public bool PanelOpened { get; init; }
    public bool WelcomeClaimed { get; init; }
    public int Day { get; init; }
    public int DailyProgress { get; init; }
    public bool DailyClaimed { get; init; }
    public ImmutableDictionary<int, int> Progress { get; init; } = ImmutableDictionary<int, int>.Empty;
    public ImmutableHashSet<int> ClaimedMissions { get; init; } = ImmutableHashSet<int>.Empty;
    public ImmutableHashSet<int> ClaimedAccumulated { get; init; } = ImmutableHashSet<int>.Empty;

    // DNF daily rollover is China 06:00 (UTC previous 22:00).
    public static int DayAt(long now) => checked((int)((now + 7200) / 86400));

    public bool Active(long now) => StartedAt > 0 && StartedAt <= now && now < EndsAt;

    public int CompletedMissions(Client110ReturnCatalog catalog)
        => catalog.Missions.Values.Count(mission => !mission.Daily && Progress.GetValueOrDefault(mission.Id) >= mission.Count);
}

public sealed record Client110ReturnPlan(
    Client110ReturnCommand Request, SessionSnapshot Context, Client110ReturnState? Previous,
    Client110ReturnState Next, LocalAssetsSnapshot Assets, long At, uint QualitySeed, uint GuildCoins);

public interface IClient110ReturnStore
{
    Task<(bool Eligible, Client110ReturnState? State)> ReadClient110ReturnAsync(LocalAccountSnapshot account, CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ReturnAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, Client110ReturnPlan plan, CancellationToken token);
}

public sealed record Client110ReturnOutcome(
    bool Accepted, Client110ReturnState? ReturnState, long At, string? Reason = null,
    LocalAccountSnapshot? Account = null, LocalAssetsSnapshot? Before = null, LocalAssetsSnapshot? Assets = null,
    uint GuildCoins = 0) : IModuleOutcome
{
    public string Status => Accepted ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Account is not null && Assets is not null ? [Account, Assets] : [];
}

public static class Client110ReturnRules
{
    public static bool IsReadyTownOrSpecialLobby(LocalAccountSnapshot account, SessionSnapshot context)
        => account.Phase == LocalEntryPhase.TownReady
            || (account.Phase == LocalEntryPhase.Selected
                && context.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Ready: true });

    public static bool CanInteract(LocalAccountSnapshot account, SessionSnapshot context)
        => IsReadyTownOrSpecialLobby(account, context)
            && account.Selected is { Gameplay.Initialized: true, Gameplay.Progression.Hp: > 0 }
            && !(context.Get<LocalDungeonState>() is { } dungeon
                && dungeon.Owner == account.OwnerGuid && dungeon.Epoch == account.Epoch
                && dungeon.CharacterId == account.Selected.Id
                && dungeon.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
            && !(context.Get<LocalTownRecovery>() is { } recovery && recovery.Current(account));

    internal static bool CanReportDungeonChat(LocalAccountSnapshot account, SessionSnapshot context,
        Client110ReturnCommand request)
        => request is { Operation: Client110ReturnOperation.ReportChatCommand, Target: 204 }
            && account.Phase == LocalEntryPhase.TownReady
            && account.Selected is { Gameplay.Initialized: true, Gameplay.Progression.Hp: > 0 }
            && context.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Ready } dungeon
            && dungeon.RunId != Guid.Empty && dungeon.Current(account)
            && !(context.Get<LocalTownRecovery>() is { } recovery && recovery.Current(account));

    internal static bool CanReportNonRewardActivity(LocalAccountSnapshot account, Client110ReturnCommand request)
        => request.Operation is Client110ReturnOperation.ReportWindowOpened
                or Client110ReturnOperation.ReportPopup
                or Client110ReturnOperation.ReportTutorial
                or Client110ReturnOperation.ReportMission
                or Client110ReturnOperation.OpenPanel
            && account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
            && account.Selected is { Gameplay.Initialized: true, Gameplay.Progression.Hp: > 0 };

    public static Client110ReturnPlan Plan(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        Client110ReturnState? previous, Client110ReturnCommand request, SessionSnapshot context,
        Client110ReturnCatalog catalog, long now, uint qualitySeed, int achievementPoints = 0)
    {
        if (catalog.Layout != Client110ReturnLayout.DailyAndThreeMilestones)
            throw new InvalidDataException("Return campaign does not support legacy claims");
        if (!before.Current(account))
            throw new LocalEntryLeaseException();
        LocalAssetsRules.Validate(before, account);
        bool canInteract = CanInteract(account, context)
            || previous is not null && (CanReportDungeonChat(account, context, request) || CanReportNonRewardActivity(account, request));
        if (!canInteract || account.Selected is not { } character
            || previous is not null && !previous.Active(now))
            throw new InvalidDataException("Return qualification is inactive");
        if (qualitySeed is 0 or >= 999999999)
            throw new InvalidDataException("Invalid return reward quality seed");
        var next = previous ?? new Client110ReturnState(now, checked(now + catalog.BenefitSeconds));
        int today = Client110ReturnState.DayAt(now);
        if (next.Day != today)
            next = next with { Day = today, DailyProgress = 0, DailyClaimed = false };
        foreach (var mission in catalog.Missions.Values)
        {
            int progress = Math.Clamp(Client110ReturnMissionProof.Check(mission, account, before, context,
                mission.Daily ? Math.Max(next.StartedAt, (long)today * 86400 - 7200) : next.StartedAt, now, catalog.FameResolver, achievementPoints), 0, mission.Count);
            if (mission.Daily && progress > next.DailyProgress)
                next = next with { DailyProgress = progress };
            else if (!mission.Daily && progress > next.Progress.GetValueOrDefault(mission.Id))
                next = next with { Progress = next.Progress.SetItem(mission.Id, progress) };
        }

        ImmutableArray<LocalAssetGrant> reward = [];
        uint guildCoins = 0;
        // Existing clients reported the newcomer rune task before the server published the account's category.
        // Both definitions have the same level, count and required matching sockets. This alias is report-only.
        int reportedId = !catalog.Newbie && request.Target == 243
            && catalog.Missions.GetValueOrDefault(218) is { Type: "rune wear", Count: 1, Level: 100 } ? 218 : request.Target;
        switch (request.Operation)
        {
            case Client110ReturnOperation.Project:
                break;
            case Client110ReturnOperation.OpenPanel when request.Target == 0:
                next = next with { PanelOpened = true };
                break;
            case Client110ReturnOperation.ClaimWelcome when request.Target == 0 && !next.WelcomeClaimed && !catalog.Welcome.IsDefaultOrEmpty:
                next = next with { WelcomeClaimed = true };
                reward = catalog.Welcome;
                break;
            // This subtype records a native client UI report. Server-owned gameplay uses its own evidence.
            case Client110ReturnOperation.ReportChatCommand when !catalog.Newbie && request.Target is 204 or 205
                && catalog.Missions.GetValueOrDefault(request.Target) is { Type: "chat command", Count: 1 } chat
                && character.Level >= chat.Level:
                next = next with { Progress = next.Progress.SetItem(chat.Id, chat.Count) };
                break;
            case Client110ReturnOperation.ReportWindowOpened when request.Target is 201 or 222:
            case Client110ReturnOperation.ReportPopup when request.Target is 201 or 222:
                if (catalog.Newbie
                    || catalog.Missions.GetValueOrDefault(request.Target) is not { Type: "popup window", Count: 1 } popup
                    || character.Level < popup.Level)
                    throw new InvalidDataException("Return operation is unavailable or has already been claimed");
                next = next with { Progress = next.Progress.SetItem(popup.Id, popup.Count) };
                break;
            case Client110ReturnOperation.ReportTutorial when request.Target is >= 0 and < 512:
                break;
            case Client110ReturnOperation.ReportMission when catalog.Missions.TryGetValue(reportedId, out var reported)
                && (reported.Daily ? next.DailyProgress : next.Progress.GetValueOrDefault(reported.Id)) >= reported.Count:
                break;
            case Client110ReturnOperation.ClaimMission when catalog.Missions.TryGetValue(request.Target, out var mission)
                && !mission.Daily && character.Level >= mission.Level && (!mission.Rewards.IsDefaultOrEmpty || mission.GuildCoins > 0)
                && next.Progress.GetValueOrDefault(mission.Id) >= mission.Count && !next.ClaimedMissions.Contains(mission.Id)
                && (mission.Type != "achievements point" || achievementPoints >= mission.Condition):
                next = next with { ClaimedMissions = next.ClaimedMissions.Add(mission.Id) };
                reward = mission.Rewards;
                guildCoins = mission.GuildCoins;
                break;
            case Client110ReturnOperation.ClaimDaily when request.Target == 0
                && catalog.Missions.Values.SingleOrDefault(row => row.Daily) is { } daily
                && !daily.Rewards.IsDefaultOrEmpty && next.DailyProgress >= daily.Count && !next.DailyClaimed:
                next = next with { DailyClaimed = true };
                reward = daily.Rewards;
                break;
            case Client110ReturnOperation.ClaimAccumulated when request.Target is >= 0 and <= 2:
                int threshold = (request.Target + 1) * 10;
                if (!catalog.Accumulated.TryGetValue(threshold, out reward) || reward.IsDefaultOrEmpty
                    || next.CompletedMissions(catalog) < threshold || next.ClaimedAccumulated.Contains(threshold))
                    throw new InvalidDataException("Accumulated return reward is unavailable");
                next = next with { ClaimedAccumulated = next.ClaimedAccumulated.Add(threshold) };
                break;
            default:
                throw new InvalidDataException("Return operation is unavailable or has already been claimed");
        }

        var proposed = reward.IsDefaultOrEmpty ? before : LocalAssetMutations.PlanChange(account, before, [],
            reward.Select(grant => LocalGiftBoxRules.Grant(grant.Template, grant.Count,
                DateTimeOffset.FromUnixTimeSeconds(now), qualitySeed)).ToImmutableArray(), new());
        return new(request, context, previous, next, proposed, now, qualitySeed, guildCoins);
    }

    public static void ValidatePlan(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        Client110ReturnState? actual, Client110ReturnPlan plan, Client110ReturnCatalog catalog, int achievementPoints = 0)
    {
        if (!SameState(actual, plan.Previous))
            throw new LocalEntryLeaseException();
        var expected = Plan(account, before, actual, plan.Request, plan.Context, catalog, plan.At, plan.QualitySeed, achievementPoints);
        if (!SameState(expected.Next, plan.Next) || expected.GuildCoins != plan.GuildCoins
            || !LocalItemRules.SameAssets(expected.Assets, plan.Assets))
            throw new InvalidDataException("Return state or reward differs from its validated operation");
    }

    public static bool SameState(Client110ReturnState? actual, Client110ReturnState? expected)
        => actual is null || expected is null ? actual == expected
            : actual.StartedAt == expected.StartedAt && actual.EndsAt == expected.EndsAt
                && actual.PanelOpened == expected.PanelOpened && actual.WelcomeClaimed == expected.WelcomeClaimed
                && actual.Day == expected.Day && actual.DailyProgress == expected.DailyProgress && actual.DailyClaimed == expected.DailyClaimed
                && actual.ClaimedMissions.SetEquals(expected.ClaimedMissions)
                && actual.ClaimedAccumulated.SetEquals(expected.ClaimedAccumulated)
                && actual.Progress.Count == expected.Progress.Count
                && actual.Progress.All(row => expected.Progress.TryGetValue(row.Key, out int count) && count == row.Value);
}

public sealed class Client110ReturnExecutor(ILocalAssetsStore assets, IClient110ReturnStore returnStore,
    Client110ReturnCatalog catalog, ICommandExecutor inner, TimeProvider? clock = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110ReturnCommand request)
            return await inner.ExecuteAsync(command, context, token);

        long now = (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
        CommandEffect Result(bool success, Client110ReturnState? state, string? reason = null)
            => new("Client110Return", new Client110ReturnOutcome(success, state, now, reason));
        var account = context.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || !LocalEntryRules.Owns(account, context.SessionId))
            return Result(false, null, "Return account lease is not current");
        bool townInteraction = Client110ReturnRules.CanInteract(account, context.Snapshot);
        if ((!townInteraction
                && !Client110ReturnRules.CanReportDungeonChat(account, context.Snapshot, request)
                && !Client110ReturnRules.CanReportNonRewardActivity(account, request))
            || account.Selected is not { } character)
            return Result(false, null, "Return system requires a ready town character");

        Client110ReturnState? previous = null;
        try
        {
            var membership = await returnStore.ReadClient110ReturnAsync(account, token);
            previous = membership.State;
            if (!membership.Eligible || previous is not null && !previous.Active(now)
                || !townInteraction && previous is null)
            {
                bool benign = request.Operation == Client110ReturnOperation.Project
                    || (request.Operation == Client110ReturnOperation.ReportTutorial && request.Target is >= 0 and < 512);
                return Result(benign, previous, benign ? null : "Return eligibility is inactive");
            }

            var published = context.Snapshot.Get<LocalAssetsSnapshot>();
            var before = await assets.ReadAssetsAsync(account, published?.BelongsTo(account) == true ? published : null, token);
            int achievementPoints = 0;
            if (returnStore is IClient110AchievementStore achievements)
            {
                try { achievementPoints = (await achievements.ReadClient110AchievementsAsync(account, token)).Points; }
                catch (Client110AchievementCatalogChangedException) { }
            }
            var plan = Client110ReturnRules.Plan(account, before, previous, request, context.Snapshot, catalog, now,
                checked((uint)RandomNumberGenerator.GetInt32(1, 999999999)), achievementPoints);
            if (Client110ReturnRules.SameState(plan.Next, previous))
                return Result(true, previous);
            var write = await returnStore.PrepareClient110ReturnAsync(account, before, plan, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, before, character, plan.Assets);
                return new("Client110Return", Prepared: new LocalDungeonPreparedEffect(write,
                    new("Client110Return", new Client110ReturnOutcome(true, plan.Next, now, Account: write.ProposedAccount,
                        Before: before, Assets: write.ProposedAssets, GuildCoins: plan.GuildCoins)),
                    Result(false, previous, "Return transaction rolled back")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException) { return Result(false, null, "Return account lease changed"); }
        catch (LocalEntryPersistenceException ex)
        {
            string reason = ex.InnerException is null
                ? ex.Phase
                : ex.Data["MySqlErrorNumber"] is int number
                    ? $"{ex.Phase} (MySql#{number}: {ex.InnerException.Message})"
                    : $"{ex.Phase} ({ex.InnerException.GetType().Name}: {ex.InnerException.Message})";
            return Result(false, previous, reason);
        }
        catch (InvalidDataException ex) { return Result(false, previous, ex.Message); }
        catch (OverflowException) { return Result(false, previous, "Return value overflow"); }
    }
}
