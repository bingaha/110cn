using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class DungeonLuckTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Ordinary luck arithmetic preserves wide rarity thresholds actual fatigue and old JSON",Rules);
        yield return ("Ordinary luck threshold supports nine rarity columns while preserving eight-column compatibility",RarityColumns);
        yield return ("Ordinary luck clock commits only selected online minutes and fences replay rollback and reconnect",ClockTransaction);
        yield return ("Ordinary luck debit shares monster death commit rollback frozen replay and durable reload",DeathTransaction);
        yield return ("Ordinary luck unknown timer COMMIT retires the owner and restores the single persisted increment",UnknownClockCommit);
    }
    private sealed class Policy:ILocalDungeonLuckPolicy
    {
        public string Hash=>new('F',64);
        public int PointsPerFatigue=>10;
        public int PointsPerPlayInterval=>10;
        public int PlayIntervalMinutes=>2;
        public int LookupMultiplier(int points)=>3000;
        public int LookupRareDeduction(int level,int gap)=>4000;
    }
    private sealed class Clock:TimeProvider
    {public long Tick;public override long TimestampFrequency=>1000;public override long GetTimestamp()=>Tick;}
    private static readonly Policy Settings=new();
    private static Task Rules()
    {
        ImmutableArray<uint> table=[500000,900000,1000000,1000000,1000001,1000002,1000003,1000004];
        Check.Equal(483334L,LocalDungeonLuckRules.Threshold(table,0,0,3000));
        Check.Equal(870000L,LocalDungeonLuckRules.Threshold(table,0,1,3000));
        Check.Equal(500000L,LocalDungeonLuckRules.Threshold(table,0,1,40000));
        Check.Equal(-7100000L,LocalDungeonLuckRules.Threshold(table,0,1,800000));
        Check.Equal(1000000L,LocalDungeonLuckRules.Threshold(table,0,2,800000));
        Check.Equal(100000,LocalDungeonLuckRules.Add(100000,10));
        Check.Equal(100000,LocalDungeonLuckRules.Add(17,100000));
        Check.Equal(99999,LocalDungeonLuckRules.Add(99995,10));
        Check.Equal(99999,LocalDungeonLuckRules.Add(5,long.MaxValue));
        Check.Equal(99999,LocalDungeonLuckRules.Deduct(100000,0));
        Check.Equal(3000,LocalDungeonLuckRules.Deduct(5000,4000));
        Check.Equal(0,LocalDungeonLuckRules.Deduct(5000,20000));
        var now=new DateTimeOffset(2026,10,25,10,0,0,TimeSpan.FromHours(8));
        var before=LocalProgressionState.Empty with {Fatigue=2,FatigueDay=LocalProgressionRules.DayKey(now),LuckPoints=5000};
        var charged=LocalProgressionRules.ChargeFatigue(before,now,true,cost:30,luck:Settings);
        Check.Equal((ushort)0,charged.Fatigue);Check.Equal(5020,charged.LuckPoints);
        Check.Equal(charged,LocalProgressionRules.ChargeFatigue(charged,now,false,cost:1,luck:Settings));
        Check.Equal(before,LocalProgressionRules.ChargeFatigue(before,now,true,exempt:true,luck:Settings));
        var reset=LocalProgressionRules.ChargeFatigue(before,now.AddDays(1),true,cost:1,luck:Settings);
        Check.Equal((ushort)155,reset.Fatigue);Check.Equal(5010,reset.LuckPoints);
        string old=JsonSerializer.Serialize(LocalProgressionState.Empty);
        Check.True(!old.Contains("Luck",StringComparison.Ordinal));
        Check.Equal(0,JsonSerializer.Deserialize<LocalProgressionState>(old)!.LuckPoints);
        Check.Throws<InvalidDataException>(()=>LocalDungeonLuckRules.Validate(before with {LuckPoints=-1}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonLuckRules.Validate(before with {LuckPlayMinutes=-1}));
        return Task.CompletedTask;
    }
    private static Task RarityColumns()
    {
        ImmutableArray<uint> table=[
            500000,900000,1000000,1000000,1000001,1000002,1000003,1000004,1000005,
            100000,200000,300000,400000,500000,600000,700000,800000,1000000];
        Check.Equal(1000005L,LocalDungeonLuckRules.Threshold(table,0,8,3000,9));
        Check.Equal(1000000L,LocalDungeonLuckRules.Threshold(table,1,8,3000,9));
        Check.Equal(85000L,LocalDungeonLuckRules.Threshold(table,1,0,3000,9));
        Check.Equal(170000L,LocalDungeonLuckRules.Threshold(table,1,1,3000,9));
        Check.Equal(1000004L,LocalDungeonLuckRules.Threshold(table[..8],0,7,3000));
        Check.Throws<InvalidDataException>(()=>LocalDungeonLuckRules.Threshold(table,0,9,3000,9));
        Check.Throws<InvalidDataException>(()=>LocalDungeonLuckRules.Threshold(table,2,0,3000,9));
        Check.Throws<InvalidDataException>(()=>LocalDungeonLuckRules.Threshold(table,0,0,3000,0));
        Check.Throws<InvalidDataException>(()=>LocalDungeonLuckRules.Threshold(table[..8],0,8,3000));
        return Task.CompletedTask;
    }
    private sealed class Fixture
    {
        public required string File;
        public required SqliteStateStore Store;
        public required LocalAccountSnapshot Account;
        public required LocalAssetsSnapshot Assets;
        public LocalDungeonLuckClock? Cursor;
        public LocalDungeonState? Run;
        public CommandContext Context()=>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)
            .Add(typeof(LocalDungeonLuckClock),Cursor??LocalDungeonLuckClock.Empty)
            .Add(typeof(LocalDungeonState),Run??LocalDungeonState.Empty)));
        public void Apply(IModuleOutcome outcome)
        {
            foreach(var state in outcome.StateChanges)
                switch(state){case LocalAccountSnapshot a:Account=a;break;case LocalAssetsSnapshot a:Assets=a;break;
                    case LocalDungeonLuckClock c:Cursor=c;break;case LocalDungeonState r:Run=r;break;}
        }
        public IModuleOutcome Commit(CommandEffect effect)
        {
            if(effect.Prepared is null){Apply(effect.Outcome!);return effect.Outcome!;}
            using(effect.Prepared)
            {
                var failed=effect.Prepared.Commit();Check.True(failed is null);
                Apply(effect.Prepared.Success.Outcome!);return effect.Prepared.Success.Outcome!;
            }
        }
        public void Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=File,Pooling=false}.ToString());db.Open();
            using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();
        }
        public static async Task<Fixture> Create(int points=5000,int minutes=0)
        {
            string file=Path.Combine(Program.Work,"luck-"+Guid.NewGuid().ToString("N")+".db");
            var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                {Gameplay=new([],new(0,13,0,0,156,156,0,100,80){LuckPoints=points,LuckPlayMinutes=minutes},LocalQuestState.Empty,true)};
            using(var write=await store.PrepareCreateAsync(account,"LuckTest",template,1,default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {write.Commit();account=write.Proposed;}
            return new(){File=file,Store=store,Account=account,Assets=await store.ReadAssetsAsync(account,default)};
        }
    }
    private static async Task ClockTransaction()
    {
        var f=await Fixture.Create(minutes:1);var clock=new Clock();
        var executor=new LocalDungeonLuckExecutor(f.Store,Settings,new FoundationExecutor(),clock);
        var tick=new LocalDungeonLuckTickCommand(f.Account.Selected!.Id,0);
        f.Commit(await executor.ExecuteAsync(tick,f.Context(),default));Check.Equal(0L,f.Cursor!.Timestamp);
        long revision=f.Account.Selected.Revision;clock.Tick=59999;
        f.Commit(await executor.ExecuteAsync(tick,f.Context(),default));Check.Equal(revision,f.Account.Selected.Revision);
        clock.Tick=60000;f.Commit(await executor.ExecuteAsync(tick,f.Context(),default));
        Check.Equal(5010,f.Account.Selected.Gameplay.Progression.LuckPoints);Check.Equal(0,f.Account.Selected.Gameplay.Progression.LuckPlayMinutes);
        revision=f.Account.Selected.Revision;clock.Tick=120000;
        f.Commit(await executor.ExecuteAsync(tick,f.Context(),default));Check.Equal(revision,f.Account.Selected.Revision);
        var fresh=tick with {ExpectedTimestamp=f.Cursor.Timestamp};
        f.Sql("CREATE TRIGGER luck_abort BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'luck rollback'); END");
        bool failed=false;try{await executor.ExecuteAsync(fresh,f.Context(),default);}catch(LocalEntryPersistenceException){failed=true;}
        Check.True(failed);Check.Equal(60000L,f.Cursor.Timestamp);
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(5010,durable.Selected!.Gameplay.Progression.LuckPoints);Check.Equal(0,durable.Selected.Gameplay.Progression.LuckPlayMinutes);
        f.Sql("DROP TRIGGER luck_abort");f.Commit(await executor.ExecuteAsync(fresh,f.Context(),default));
        Check.Equal(1,f.Account.Selected.Gameplay.Progression.LuckPlayMinutes);
        // Selection resets the cursor even when reselecting the same UID
        // between two timer polls. Offline time never earns points.
        f.Apply(new LocalEntryOutcome(LocalEntryStatus.Selected,f.Account,true));Check.Equal(LocalDungeonLuckClock.Empty,f.Cursor);
        clock.Tick=86400000;f.Commit(await executor.ExecuteAsync(tick,f.Context(),default));
        Check.Equal(5010,f.Account.Selected.Gameplay.Progression.LuckPoints);Check.Equal(1,f.Account.Selected.Gameplay.Progression.LuckPlayMinutes);
        Check.True(!LocalDungeonLuckClock.Due(f.Cursor,f.Account,clock));
        f.Commit(await executor.ExecuteAsync(tick with {Character=99},f.Context(),default));
        Check.Equal(86400000L,f.Cursor!.Timestamp);
        clock.Tick+=60000;f.Commit(await executor.ExecuteAsync(tick with {ExpectedTimestamp=f.Cursor.Timestamp},f.Context(),default));
        durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(5020,durable.Selected!.Gameplay.Progression.LuckPoints);Check.Equal(0,durable.Selected.Gameplay.Progression.LuckPlayMinutes);
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint a,uint b,uint c,decimal d)=>25;}
    private sealed class Drops:ILocalDungeonDropCatalog
    {
        public int Calls;
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState r,ushort a,LocalDungeonMonster m)=>throw new InvalidOperationException("Character plan was bypassed");
        public LocalDungeonDropPlan Plan(LocalDungeonState r,ushort a,LocalDungeonMonster m,LocalCharacter c)
        {
            Calls++;int before=c.Gameplay.Progression.LuckPoints;
            var item=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new string('A',64));
            return new([new(0,item,345678901,45)],new(LocalDungeonLuckRules.Version,Settings.Hash,c.Level,before,
                LocalDungeonLuckRules.Deduct(before,4000),[new(120,5,4000,before,LocalDungeonLuckRules.Deduct(before,4000))]));
        }
    }
    private static async Task DeathTransaction()
    {
        var f=await Fixture.Create();var room=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=new('A',64)};
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3],definition)
            {RunId=Guid.NewGuid(),ActorFirst=402,Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var drops=new Drops();var executor=new LocalDungeonCombatExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog([]),
            new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true,drops);
        var body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,402);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected.Id);body[30]=1;
        var command=new LocalDungeonDeathCommand(402,f.Account.Selected.Id,body.ToImmutableArray());
        // Receipt history moved to the dedicated table in schema25. Trigger
        // the same SQLite abort at the actual gameplay write boundary.
        f.Sql("CREATE TRIGGER luck_death_abort BEFORE UPDATE OF receipts_json ON local_character_receipts BEGIN SELECT RAISE(ABORT,'death rollback'); END");
        var failed=await executor.ExecuteAsync(command,f.Context(),default);Check.True(failed.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(5000,durable.Selected!.Gameplay.Progression.LuckPoints);Check.True(f.Assets.Receipts.IsEmpty);
        f.Sql("DROP TRIGGER luck_death_abort");
        var success=await executor.ExecuteAsync(command,f.Context(),default);
        Check.Equal(5000,f.Account.Selected.Gameplay.Progression.LuckPoints);f.Commit(success);
        Check.Equal(3000,f.Account.Selected.Gameplay.Progression.LuckPoints);Check.Equal(2,drops.Calls);
        var frozen=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run!,room,402);
        Check.Equal(5000,frozen.Luck!.Before);Check.Equal(3000,frozen.Luck.After);
        f.Commit(await executor.ExecuteAsync(command,f.Context(),default));Check.Equal(2,drops.Calls);
        Check.Equal(3000,f.Account.Selected.Gameplay.Progression.LuckPoints);
        durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(3000,durable.Selected!.Gameplay.Progression.LuckPoints);
        Check.Equal(1,(await f.Store.ReadAssetsAsync(durable,default)).Receipts.Count);
        Check.Throws<InvalidDataException>(()=>LocalDungeonLuckRules.ValidateProof(frozen.Luck with {After=3001}));
    }
    private sealed record Seed(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticLuck";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Cursor!];}
    private sealed class Bootstrap(Fixture fixture):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>ValueTask.FromResult(new CommandEffect("SyntheticLuck",new Seed(fixture)));}
    private sealed class LostStore(SqliteStateStore actual,Exception fault):ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new LostWrite(await actual.PrepareGameplayChangeAsync(expected,before,character,next,token),fault);
    }
    private sealed class LostWrite(IPreparedLocalAssetsWrite actual,Exception fault):IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
        public void Commit(){actual.Commit();throw fault;}
        public void Dispose()=>actual.Dispose();
    }
    private static async Task UnknownClockCommit()
    {
        var f=await Fixture.Create(minutes:1);var clock=new Clock{Tick=60000};
        f.Cursor=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,0);
        var fault=new IOException("Synthetic lost luck COMMIT reply");
        await using var owner=new GameSession(8,new LocalDungeonLuckExecutor(new LostStore(f.Store,fault),Settings,new Bootstrap(f),clock));
        await owner.SubmitAsync(new ObserveFrameCommand("seed"));
        Exception? seen=null;
        try{await owner.SubmitAsync(new LocalDungeonLuckTickCommand(f.Account.Selected.Id,0));}catch(Exception error){seen=error;}
        Check.True(ReferenceEquals(fault,seen));Check.True(!owner.Snapshot.Active);
        Check.True(ReferenceEquals(fault,owner.UncertainCommit!.Cause));
        Check.Equal(5000,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.LuckPoints);
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(5010,durable.Selected!.Gameplay.Progression.LuckPoints);Check.Equal(0,durable.Selected.Gameplay.Progression.LuckPlayMinutes);
        Check.True((await f.Store.ReadAssetsAsync(durable,default)).Receipts.IsEmpty);
    }
}
