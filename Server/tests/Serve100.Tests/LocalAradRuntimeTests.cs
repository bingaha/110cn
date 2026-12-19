using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAradRuntimeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Arad real region catalog, map gates, daily limits and settlement replays",Regions);
        yield return ("Arad native battle packets use the revision-specific layouts",Packets);
        yield return ("Arad tutorial reward is granted once and funds the first recruit",TutorialReward);
        yield return ("Arad native TCP opens the roster, recovers a failed settlement and reloads MySQL progress",()=>RoundTrip(false));
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is not null)
            yield return ("110CN Arad C1800 projects the native roster, handles rejection and replay, and reloads MySQL",()=>RoundTrip(true));
    }

    private static Task Regions()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=LocalAradRuntimeResources.Read(pvf);
        var economy=LocalAradEconomyResources.Read(pvf);
        var now=new DateTimeOffset(2026,11,19,5,59,59,TimeSpan.FromHours(8));
        var empty=catalog.Refresh(new(),now,123);
        Check.Equal(8,catalog.Regions.Count);Check.Equal(816,catalog.DungeonExperience.Count);
        Check.Equal(1156,catalog.DungeonExperience[1]);Check.Equal(1592,catalog.DungeonExperience[10001]);
        Check.True(catalog.CharacterAttributes.ContainsKey((0,1)));
        Check.True(empty.Regions.Attributes.Values.All(attrs=>attrs.Distinct().Count()==3));
        var first=catalog.Regions[1];var second=catalog.Regions[2];
        Check.True(catalog.Unlocked(empty,first,0));Check.True(!catalog.Unlocked(empty,first,1));
        Check.True(!catalog.Unlocked(empty,second,0));
        var normal=empty with {Regions=empty.Regions with {Progress=empty.Regions.Progress.Add(1,new(first.NormalLast,first.HardFirst-1))}};
        Check.True(catalog.Unlocked(normal,first,1));Check.True(catalog.Unlocked(normal,second,0));
        Check.True(!catalog.Unlocked(normal,second,1));
        // At 06:00 China time, reset limited entries and preserve cleared maps.
        var limited=normal with {Regions=normal.Regions with {LimitedClears=1}};
        Check.True(ReferenceEquals(limited,catalog.Refresh(limited,now,845)));
        var tomorrow=catalog.Refresh(limited,now.AddSeconds(1),845);
        Check.Equal(0u,tomorrow.Regions.LimitedClears);Check.Equal(first.NormalLast,tomorrow.Regions.Progress[1].Normal);
        var reward=catalog.Reward(new(Guid.NewGuid(),1,1,1,0,0,now,now,[],0,0,0,0,0));
        Check.True(reward.Total>=1&&reward.Remainder>=0&&reward.Remainder<1);
        Check.True(economy.Level((uint)catalog.DungeonExperience[1])==1);
        return Task.CompletedTask;
    }

    private static byte[] Start(uint character,int map=1,int mode=0,int difficulty=0,int grade=0)=>
        new PacketWriter().I32(1).I32(map).I32(mode).I32(difficulty).I32(grade)
            .U32(1).U32(character).U32(0).Raw(new byte[36]).Bytes();

    private static Task TutorialReward()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,budgetPolicy:config.ResourceBudget);
        var catalog=LocalAradEconomyResources.Read(pvf);
        Check.Equal(10316385u,catalog.TutorialRewardItem);
        Check.Equal(10u,catalog.TutorialRewardCount);
        var now=new DateTimeOffset(2026,11,19,5,59,59,TimeSpan.FromHours(8));
        var character=new LocalCharacter(1,0,"AradTutorial",0,90,0,0,new LocalCharacterStats(ImmutableDictionary<string,long>.Empty),38,1,0,0,0,0,"");
        var shop=new LocalAdventureEconomyCatalog(40,ImmutableDictionary<int,ulong>.Empty,1,1,1,1,1,100,1,1,
            ImmutableDictionary<byte,LocalAdventureShop>.Empty,ImmutableDictionary<(byte,uint),LocalAdventureOffer>.Empty);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character)
            {Adventure=new LocalAdventureState{Name="AradTutorial"}};
        account=account with {AdventureEconomy=shop};
        var roster=new LocalAradRoster([],[]);
        var first=LocalAradRecruitment.Plan(account,0,roster,new(1801,default,0),0,true,now,catalog,
            LocalAradRecruitment.Roll(catalog,0));
        var state=first.Adventure.Arad;
        Check.Equal(1,first.Results.Length);
        Check.Equal(1,state.Mercenaries.Count);
        Check.True(state.TutorialRewardClaimed);
        Check.Equal(9u,state.Items[10316385]);
        var restored=System.Text.Json.JsonSerializer.Deserialize<LocalAradAccountState>(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state))!;
        Check.True(state.Same(restored));
        var replayAccount=account with {Adventure=first.Adventure};
        var replay=LocalAradRecruitment.Plan(replayAccount,0,roster,new(1801,default,0),0,false,now,catalog,[]);
        Check.True(replay.Replay);
        Check.Equal(9u,replay.Adventure.Arad.Items[10316385]);
        var next=LocalAradRecruitment.Plan(replayAccount,0,roster,new(1801,default,1),1,true,now,catalog,
            LocalAradRecruitment.Roll(catalog,1));
        Check.Equal(9u,next.Adventure.Arad.Items[10316385]);
        var seeded=new LocalAradAccountState{Items=ImmutableDictionary<uint,uint>.Empty.Add(10316361,2)};
        Check.True(ReferenceEquals(seeded,LocalAradEconomyRules.ApplyTutorialReward(seeded,catalog)));
        return Task.CompletedTask;
    }

    private static Task Packets()
    {
        byte[] start=Start(18);Check.Equal(68,start.Length);
        Check.Equal(18u,LocalAradRuntimePackets.Start([..start,0,0,0,0]).Members[0].Character);
        Check.Throws<ProtocolException>(()=>LocalAradRuntimePackets.Start([..start,0,0,0,1]));
        Check.Throws<ProtocolException>(()=>LocalAradRuntimePackets.Start(new byte[80]));
        Check.Equal(1u,LocalAradRuntimePackets.Value(1794,[1,0,0,0,..new byte[12]]));
        Check.Throws<ProtocolException>(()=>LocalAradRuntimePackets.Value(1876,new byte[8]));
        Check.Equal(1u,LocalAradRuntimePackets.Value(1800,[1,0,0,0,0,0,0,0]));
        Check.Equal(77,LocalAradRuntimePackets.Units([new(1,18,0,"冒险",4,0,1,1,0,1500,0,0)],0).Length);
        Check.Equal(19,LocalAradRuntimePackets.End(true,10,1,10,0).Length);
        return Task.CompletedTask;
    }

    private sealed record Initial(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"Ready";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town,Ready:true){SelectionGeneration=1}];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor next):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>
            command is ObserveFrameCommand {Name:"AradTestReady"}
                ?ValueTask.FromResult(new CommandEffect("AradTestReady",new Initial(fixture.Account,fixture.Assets)))
                :next.ExecuteAsync(command,context,token);
    }

    private static void VerifyTour(LocalAccountSnapshot account,ILocalAradRosterProvider provider,LocalAradRuntimeCatalog catalog,LocalAradEconomyCatalog economy)
    {
        var now=new DateTimeOffset(2026,11,18,12,0,0,TimeSpan.FromHours(8));
        var adventure=account.Adventure with {Arad=catalog.Refresh(new(TutorialCompleted:true),now,117)};
        var source=provider.Freeze(account);
        var member=new LocalAradMember(LocalAdventureRules.CandidateGroup,account.Selected!.Id,0);
        var first=catalog.Regions[1];
        for(int difficulty=0;difficulty<=1;difficulty++)
        {
            var (start,last)=first.Range(difficulty);
            for(int map=start;map<=last;map++)
            {
                var roster=source.Build(account,adventure.Arad);
                var entry=new LocalAradRuntimeRequest(1793,Region:1,Dungeon:map,Mode:map==start?0:2,Difficulty:difficulty,
                    Members:[member,default,default,default]);
                adventure=LocalAradCombat.Apply(account,adventure,entry,roster,catalog,economy,now).Adventure;
                now=now.AddSeconds(30);
                var end=LocalAradCombat.Apply(account,adventure,new(1794,1),roster,catalog,economy,now);
                Check.True(end.End!.NewRecord);Check.Equal((uint)((map-start+1)*30),end.End.Seconds);
                adventure=end.Adventure;
            }
        }
        var progress=adventure.Arad.Regions.Progress[1];
        Check.Equal(first.NormalLast,progress.Normal);Check.Equal(first.HardLast,progress.Hard);
        Check.True(catalog.Unlocked(adventure.Arad,catalog.Regions[2],0));Check.True(catalog.Unlocked(adventure.Arad,first,1));
        Check.True(!catalog.Unlocked(adventure.Arad,catalog.Regions[2],1));
    }

    private sealed class Client110Channel : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return ValueTask.CompletedTask;
            var body=LocalChannelInformationPackets.Create(19,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(LocalChannelInformationPackets.CodecMaterialLength),client110:true);
            return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1,0,body),token);
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }

    private static async Task RoundTrip(bool client110)
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(
            client110?Environment.GetEnvironmentVariable("DNF110_PVF_PATH")!:config.PvfPath,
            client110?Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH"):config.ClientProfilePath,
            budgetPolicy:client110?ResourceBudgetPolicy.Client110:ResourceBudgetPolicy.Default100);
        var catalog=LocalAradRuntimeResources.Read(pvf);var economy=LocalAradEconomyResources.Read(pvf);
        var directory=LocalAdventureDirectoryCatalog.Read(pvf);var conquest=LocalAradConquestResources.Load(pvf);
        var roster=new LocalAradRosterProvider(pvf,directory,catalog,economy);
        await using var db=await MySqlTestDatabase.CreateAsync();
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql(database:db);
        var store=(MySqlStateStore)fixture.AssetsStore;
        var shop=LocalAdventureEconomyResources.Read(pvf);
        var items=new LocalPvfItemTemplates(pvf);
        if(client110)LocalAradConquestResources.PrepareRewards(pvf,items,conquest);
        else
        {
            LocalAdventureEconomyResources.PrepareProducts(pvf,shop,items);
            Check.True(shop.AccountRubies.Contains(10316361u));
        }
        var character=fixture.Account.Selected!;
        await fixture.Save(character with {Level=90,Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=0x21}}});
        store.BindAdventureEconomy(shop);
        const string name="AradTeam";
        await using(var connection=await db.Factory.OpenAsync(default))
        {
            using var seed=connection.CreateCommand();
            seed.CommandText="INSERT INTO local_account_adventure(account,name_key,state_json) VALUES(@account,@key,@state)";
            seed.Parameters.AddWithValue("@account",fixture.Account.Account);
            seed.Parameters.AddWithValue("@key",Encoding.UTF8.GetBytes(LocalEntryRules.NameKey(name)));
            seed.Parameters.AddWithValue("@state",JsonSerializer.SerializeToUtf8Bytes(new LocalAdventureState {Name=name,CreatedDate=20261119,
                Arad=client110?new(){Items=ImmutableDictionary<uint,uint>.Empty.Add(10316361,2)}:new()}));
            await seed.ExecuteNonQueryAsync();
        }
        var purchases=new LocalAdventurePurchaseExecutor(store,store,new(items,new LocalGameplayRulesTests.ProgressionCatalog(),
            new LocalGameplayRulesTests.SkillsCatalog()),new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()));
        var executor=new LocalAradRuntimeExecutor(store,store,roster,catalog,economy,conquest,purchases);
        await using var owner=new GameSession(8,new Bootstrap(fixture,executor));
        await fixture.Reconnect(owner.Id);
        if(!client110)VerifyTour(fixture.Account,roster,catalog,economy);
        await owner.SubmitAsync(new ObserveFrameCommand("AradTestReady"));
        var routes=LocalAradRuntimeModule.Routes(directory,catalog,conquest,client110).Concat(LocalAdventureEconomyModule.Routes(directory,fixture.Catalog))
            .Concat(LocalAradEconomyModule.Routes(directory,economy,account=>roster.Freeze(account).Build));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,Client110BridgeEnabled=client110},new RouteRegistry(LocalRevivalModule.Routes(routes)),new MemorySink(),NullLogger.Instance,()=>owner,client110?new Client110Channel():null);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        async Task<Client110PacketCrypto> ReadKeyAsync()
        {
            var frame=await Client110HostM8Tests.Read110GameFrameAsync(socket);
            Check.Equal((byte)0,frame.Class);
            Check.Equal((ushort)1,frame.Opcode);
            Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(Client110PacketCrypto.DecryptN1(frame.EncryptedBody),out var keys));
            return new(keys);
        }
        using var crypto=client110?await ReadKeyAsync():null;
        var bootstrap=LocalAradConquestModule.Frames(new(),conquest,DateTimeOffset.UnixEpoch,client110)[0];
        Check.Equal((ushort)1969,bootstrap.Opcode);Check.Equal(client110?12028:8020,bootstrap.Body.Length);
        var onEntry=new List<WirePacket>();
        var context=new RouteContext(owner,(frame,_)=>{onEntry.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        if(!client110)
        {
            await LocalAdventureModule.SynchronizeAsync(context,fixture.Account,directory,4,default,bootstrap.Body);
            Check.True(onEntry.TakeLast(2).Select(p=>p.Opcode).SequenceEqual(new ushort[]{1883,1969}));
            Check.Bytes(bootstrap.Body,onEntry[^1].Body);
        }
        LocalAdventureState Current()=>owner.Snapshot.Get<LocalAccountSnapshot>()!.Adventure;
        async Task<byte[]> Request(ushort opcode,ushort sequence,byte[] body,params ushort[] notices)
        {
            if(crypto is null)await LocalEntryTests.Send(socket,opcode,body,sequence);
            else await CounterTests.Write(socket,Client110PacketCodec.EncodeGameC2S(1,opcode,sequence,body,crypto));
            async Task<byte[]> ReadBodyAsync(byte kind,ushort expected,int? size=null)
            {
                if(crypto is null)return (await LocalEntryTests.ReadExpected(socket,kind,expected,sequence)).Body;
                var frame=await Client110HostM8Tests.Read110GameFrameAsync(socket);
                Check.Equal(kind,frame.Class);
                Check.Equal(expected,frame.Opcode);
                Check.Equal(frame.Crc,PacketCodec.Checksum(frame.EncryptedBody));
                byte[] plain=crypto.Decrypt(frame.Opcode,frame.EncryptedBody);
                if(frame.Compressed)plain=Compression.Expand(plain);
                if(size is not {} length)return plain;
                Check.Equal(frame.Compressed?length:Client110PacketCrypto.PaddedLength(expected,length),plain.Length);
                Check.True(plain.AsSpan(length).IndexOfAnyExcept((byte)0)==-1);
                return plain[..length];
            }
            foreach(var notice in notices)
            {
                int? size=client110?notice switch {1880=>77,1881=>176,1882=>8,1879=>4,1878=>12,1969=>12028,1970=>2048,13=>191,1883=>11,_=>null}:null;
                var bodyBytes=await ReadBodyAsync(0,notice,size);
                if(notice==1880)
                {
                    Check.Equal(77,bodyBytes.Length);
                    Check.Equal((byte)(client110?5:4),bodyBytes[47]);
                }
                if(notice==1881)Check.Equal(client110?176:140,bodyBytes.Length);
                if(notice==1969)Check.Equal(client110?12028:8020,bodyBytes.Length);
            }
            var ack=await ReadBodyAsync(1,opcode);
            if(!client110)return ack;
            int ackLength=ack[0]==1?1:3;
            Check.True(ack.AsSpan(ackLength).IndexOfAnyExcept((byte)0)==-1);
            return ack[..ackLength];
        }
        async Task Sql(string sql)
        {
            await using var connection=await db.Factory.OpenAsync(default);
            using var command=connection.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
        }
        if(client110)
        {
            Check.Equal(8,catalog.Regions.Count);
            Check.Equal(3,conquest.Zones.Count);
            Check.Equal(5,economy.GradeWeights.Length);
            Check.True(catalog.Regions[1].LimitedMaps.SequenceEqual(new[]{20001,20002,20003,20004,20040}));
            Check.Equal(100001,catalog.Regions[1].KingFirst);
            Check.Bytes([0,3,0],await Request(1800,1,[0,1]));
            Check.Bytes([0,195,0],await Request(1800,2,[255]));
            await Sql("CREATE TRIGGER arad_test_fail BEFORE UPDATE ON local_account_adventure FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test opening rollback'");
            Check.Bytes([0,3,0],await Request(1800,3,[0]));
            Check.True(!Current().Arad.TutorialCompleted);
            await Sql("DROP TRIGGER arad_test_fail");
        }
        ushort[] rosterNotices=[1881,1880,1882,1969,1970,1879,1878,13,1883,1331];
        Check.Bytes([1],await Request(1800,client110?(ushort)4:(ushort)5,[0],rosterNotices));
        Check.True(Current().Arad.TutorialCompleted);
        if(client110)
        {
            var saved=Current();
            Check.Bytes([1],await Request(1800,4,[0],rosterNotices));
            Check.True(saved.Same(Current()));
            Check.Bytes([1],await Request(1800,5,[0],rosterNotices));
            Check.True(saved.Same(Current()));
            socket.Close();
            await fixture.Reconnect(Guid.NewGuid());
            Check.True(saved.Same(fixture.Account.Adventure));
            return;
        }
        Check.Equal((byte)0,(await Request(1793,6,Start(character.Id,2)))[0]);
        Check.Bytes([1],await Request(1793,7,Start(character.Id)));
        Check.Bytes([1],await Request(1876,8,[1,0,0,0]));
        Check.Equal((byte)0,(await Request(1876,9,[2,0,0,0]))[0]);
        var balance=Current().Points3;
        await Sql("CREATE TRIGGER arad_test_fail BEFORE UPDATE ON local_account_adventure FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test settlement rollback'");
        Check.Equal((byte)0,(await Request(1794,10,[1,0,0,0]))[0]);Check.True(Current().Arad.Battle!=null);
        Check.Equal(balance,Current().Points3);
        await Sql("DROP TRIGGER arad_test_fail");
        ushort[] settled=[1881,1880,1882,1878,13,1883,1331];
        var first=await Request(1794,11,[1,0,0,0],settled);
        Check.Equal((byte)1,first[0]);Check.Equal((byte)1,first[1]);Check.Equal(19,first.Length);
        var paid=Current();Check.True(paid.Points3>balance);Check.Equal(1156u,paid.Arad.CharacterExperience[character.Id]);
        Check.Equal(1,paid.Arad.Regions.Progress[1].Normal);
        Check.Bytes(first,await Request(1794,12,[1,0,0,0],settled));
        Check.True(paid.Same(Current()));
        Check.Bytes([1],await Request(1793,13,Start(character.Id,2,2)));
        var exit=await Request(1794,14,[0,0,0,0],settled);
        Check.Equal((byte)1,exit[0]);Check.Equal(paid.Points3,Current().Points3);
        Check.Bytes([1],await Request(1793,15,Start(character.Id,20001,0,2)));
        await Request(1794,16,[1,0,0,0],settled);
        var persisted=Current();
        Check.Equal(1u,persisted.Arad.Regions.LimitedClears);
        Check.Equal((uint)catalog.LimitedItems[0],persisted.Arad.Items[catalog.LimitedRewardItem]);
        Check.True(persisted.Points3>paid.Points3);
        if(catalog.DailyLimitedClears==1)Check.Equal((byte)0,(await Request(1793,17,Start(character.Id,20001,0,2)))[0]);
        const uint ruby=10316361;
        var product=shop.Offers.Values.Single(offer=>offer.ItemId==ruby);
        var purchase=new PacketWriter().U8(product.Category).U32(ruby).U32(1).Bytes();
        Check.Bytes([1],await Request(1406,18,purchase,13,1331,1337));
        Check.Equal(1u,Current().Arad.Items[ruby]);
        Check.True(!LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Any(item=>item.Template.TemplateId==ruby));
        int picks=checked((int)Current().Arad.Items[catalog.LimitedRewardItem]+1);
        for(int i=0;i<picks;i++)
            Check.Equal((byte)1,(await Request(1801,(ushort)(19+i),[0,0,0,0],1880,1882,13,1883,14))[0]);
        persisted=Current();
        Check.Equal(0u,persisted.Arad.Items.GetValueOrDefault(ruby));Check.True(persisted.Arad.Mercenaries.Count>0);
        socket.Close();
        await fixture.Reconnect(Guid.NewGuid());
        Check.True(persisted.Same(fixture.Account.Adventure));
    }
}
