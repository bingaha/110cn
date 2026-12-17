using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalDungeonLuckPolicy
{
    string Hash {get;}
    int PointsPerFatigue {get;}
    int PointsPerPlayInterval {get;}
    int PlayIntervalMinutes {get;}
    int LookupMultiplier(int points);
    int LookupRareDeduction(int characterLevel,int absoluteGradeDifference);
}

public sealed record LocalDungeonLuckDebit(uint Item,int Grade,int Percent,int Before,int After);
public sealed record LocalDungeonLuckProof(string Version,string Hash,byte CharacterLevel,int Before,int After,
    ImmutableArray<LocalDungeonLuckDebit> Debits);
public sealed record LocalDungeonDropPlan(ImmutableArray<LocalDungeonDropReward> Rewards,LocalDungeonLuckProof? Luck=null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangStaticChestProof? WeiyangStaticChest {get;init;}
}

public static class LocalDungeonLuckRules
{
    // Native N9 resource shape; solo arithmetic/lifecycle reconstructed from
    // the older server. Wide intermediates are an explicit N9 adaptation,
    // not a claim that the old signed 32-bit overflow was recovered behavior.
    public const string Version="OrdinarySoloLuck/v1;wide-integer-percent;character-owner;generation-debit";
    public static void Validate(LocalProgressionState state)
    {
        if(state.LuckPoints is <0 or >100000||state.LuckPlayMinutes<0)
            throw new InvalidDataException("Invalid saved ordinary luck state");
    }
    public static int Add(int points,long increment)
    {
        if(points is <0 or >100000||increment<0)throw new InvalidDataException("Invalid luck accrual");
        if(points==100000||increment==100000)return 100000;
        return increment>=99999?99999:checked((int)Math.Min(99999,points+increment));
    }
    public static int Deduct(int points,int percent)
    {
        if(points is <0 or >100000||percent<0)throw new InvalidDataException("Invalid luck deduction");
        // The old setter clamps even a zero-rate deduction of the 100000
        // sentinel back to 99999. Accrual alone preserves that sentinel.
        return checked((int)Math.Clamp(points-(long)points*percent/10000,0,99999));
    }
    public static long Threshold(ImmutableArray<uint> table,int profile,int rarity,int multiplier,int columns=8)
    {
        if(columns<=0||profile<0||rarity<0||rarity>=columns||(long)(profile+1)*columns>table.Length||multiplier<0)
            throw new InvalidDataException("Incomplete luck rarity profile");
        int offset=checked(profile*columns);
        long adjustment=-((long)table[offset+2]-table[offset+1])*multiplier/10000;
        long delta=rarity==1?adjustment:rarity==0&&table[offset+1]!=0
            ?table[offset]*adjustment/table[offset+1]:0;
        return table[offset+rarity]+delta;
    }
    public static void ValidateProof(LocalDungeonLuckProof? proof)
    {
        if(proof is null)return;
        if(proof.Version!=Version||proof.Hash.Length!=64||!proof.Hash.All(Uri.IsHexDigit)
            ||proof.CharacterLevel==0||proof.Before is <0 or >100000||proof.After is <0 or >100000
            ||proof.Debits.IsDefault||proof.Debits.Length>LocalDungeonDropRules.MaximumDropsPerDeath)
            throw new InvalidDataException("Invalid frozen luck qualification");
        int points=proof.Before;
        foreach(var debit in proof.Debits)
        {
            if(debit.Item==0||debit.Grade is <1 or >255||debit.Before!=points||debit.Percent<0
                ||debit.After!=Deduct(points,debit.Percent))throw new InvalidDataException("Invalid frozen luck debit");
            points=debit.After;
        }
        if(points!=proof.After)throw new InvalidDataException("Frozen luck balance differs from its debits");
    }
}

// The timer owns only its monotonic cursor. Points and elapsed whole minutes
// belong to the selected character and commit through the existing store.
public sealed record LocalDungeonLuckClock(Guid Owner,long Epoch,ushort Character,long Timestamp) : IModuleState
{
    public static LocalDungeonLuckClock Empty {get;}=new(Guid.Empty,0,0,0);
    public bool Current(LocalAccountSnapshot? account)=>account is {Phase:LocalEntryPhase.TownReady,Selected.Gameplay.Initialized:true}
        &&Owner==account.OwnerGuid&&Epoch==account.Epoch&&Character==account.Selected.Id;
    public static bool Due(LocalDungeonLuckClock? clock,LocalAccountSnapshot? account,TimeProvider time)
        =>account is {Phase:LocalEntryPhase.TownReady,Selected.Gameplay.Initialized:true}
            ?clock?.Current(account)!=true||time.GetElapsedTime(clock.Timestamp,time.GetTimestamp())>=TimeSpan.FromMinutes(1)
            :clock is {Owner:var owner}&&owner!=Guid.Empty;
}
public sealed record LocalDungeonLuckTickCommand(ushort Character,long ExpectedTimestamp) : SessionCommand;
public sealed record LocalDungeonLuckTickOutcome(string Status,LocalDungeonLuckClock? Clock=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null) : IModuleOutcome
{
    public LocalEquipmentSelectionPending? SelectionPending {get;init;}
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(Clock is null)return [];
            if(Account is null||Assets is null)return [Clock];
            return SelectionPending is null?[Account,Assets,Clock]:[Account,Assets,Clock,SelectionPending];
        }
    }
}
public sealed class LocalDungeonLuckExecutor(ILocalAssetsStore store,ILocalDungeonLuckPolicy policy,ICommandExecutor inner,
    TimeProvider? timeProvider=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDungeonLuckTickCommand tick)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Result(string status,LocalDungeonLuckClock? clock=null)=>new("LocalDungeonLuck",new LocalDungeonLuckTickOutcome(status,clock));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var clock=context.Snapshot.Get<LocalDungeonLuckClock>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected.Gameplay.Initialized:true})
            return Result("Inactive",LocalDungeonLuckClock.Empty);
        var character=account.Selected;
        if(tick.Character!=character.Id)return Result("Stale");
        long now=_time.GetTimestamp();
        if(clock?.Current(account)!=true)return Result("Started",new(account.OwnerGuid,account.Epoch,character.Id,now));
        if(tick.ExpectedTimestamp!=clock.Timestamp||_time.GetElapsedTime(clock.Timestamp,now)<TimeSpan.FromMinutes(1))return Result("Skipped");
        var progress=character.Gameplay.Progression;LocalDungeonLuckRules.Validate(progress);
        long minutes=(long)progress.LuckPlayMinutes+1;
        bool grant=minutes>=policy.PlayIntervalMinutes;
        var nextProgress=progress with {LuckPlayMinutes=grant?0:checked((int)minutes),
            LuckPoints=grant?LocalDungeonLuckRules.Add(progress.LuckPoints,policy.PointsPerPlayInterval):progress.LuckPoints};
        var nextClock=clock with {Timestamp=now};
        if(nextProgress==progress)return Result("Unchanged",nextClock);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);
        var next=character with {Gameplay=character.Gameplay with {Progression=nextProgress}};
        var write=await store.PrepareGameplayChangeAsync(account,assets,next,assets,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,next,assets);
            var accrued=new LocalDungeonLuckTickOutcome("Accrued",nextClock,write.ProposedAccount,write.ProposedAssets);
            var pending=context.Snapshot.Get<LocalEquipmentSelectionPending>();
            var townScene=LocalChannelTownScene.CaptureTown(context,account);
            if(pending is not null && (!LocalChannelTownScene.RequiresScene(context)||townScene is not null)
                && pending.Current(account,assets,townScene) && assets.AccountRevision==write.ProposedAssets.AccountRevision)
                accrued=accrued with {SelectionPending=pending with {LastLuckRevision=write.ProposedAssets.Revision}};
            return new("LocalDungeonLuck",Prepared:new LocalDungeonPreparedEffect(write,
                new("LocalDungeonLuck",accrued),
                Result("RolledBack")));
        }
        catch{write.Dispose();throw;}
    }
}
