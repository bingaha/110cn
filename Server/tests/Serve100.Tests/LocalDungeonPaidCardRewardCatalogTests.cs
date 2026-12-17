using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    private const string CommonHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ClearHash="BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private static readonly Guid RunId=Guid.Parse("12345678-1234-5678-90ab-1234567890ab");
    private static readonly string Common="[gold drop ref table]\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} 100 0"));
    private static readonly string Clear="""
        [drop prob count]
        1
        [drop prob]
        `default` 1 200 10000 0 `event` 1 200 9000 100
        [/drop prob]
        [basis of rarity dicision]
        1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        [gold card create rate]
        1
        [drop item type prob]
        0 10000 0 0
        [dungeon difficulty drop bonusrate]
        0 0 0 0 0
        [gold card cost table]
        """+"\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} {120*level-20}"))+"""

        [/gold card cost table]
        [item drop ref table]
        """+"\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} 7 3"))+"""

        [gold card blank item]
        [/gold card blank item]
        [specific goldcard group]
        [reward group]
        100
        [reward dungeon type list]
        0 8
        [/reward dungeon type list]
        [reward item list]
        1234 10000 1
        [/reward item list]
        [/reward group]
        [/specific goldcard group]
        [cardslot specific reward table]
        [table]
        `fixture` `card 1` 1234 10000 1
        [/table]
        [/cardslot specific reward table]
        """;
    private const string Equipment="""
        [grade]
        22
        [rarity]
        0
        [creation rate]
        2
        [minimum level]
        20
        [equipment type]
        `[weapon]` 18
        [attach type]
        `[free]`
        [usable job]
        `[all]`
        [durability]
        45
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var row in FarmingPremiumCases())yield return row;
        yield return("Ghent premium source exact chance boundary booster weights prepared variants and legacy fallback",GhentPremiumPlan);
        yield return("Ghent premium source rejects malformed price probability booster lifecycle and instance qualification",GhentPremiumMalformed);
        yield return("Paid card resources reject incomplete levels malformed prices profiles and candidate identities",Malformed);
        yield return("Paid card deterministic weighted plan creates one complete ordinary item without blank bonus",StablePlan);
        yield return("Paid card unsupported empty and creation failures keep original weights and never charge or reroll",Unavailable);
        yield return("Paid card identity preserves all profiles special fields byte hashes and prepared run boundaries",Identity);
        yield return("Paid card resources accept rarity eight only in their nine-column layout",NineColumnRarity);
    }
    private static LocalDungeonDefinition Definition(string hash=CommonHash)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        return new(3,1,0,0,0,room){Rooms=[room],ResourceHash=hash};
    }
    private static LocalDungeonState Run(LocalDungeonDefinition definition,byte level=22,uint seed=0)=>new(Guid.NewGuid(),1,1,
        LocalDungeonPhase.Ready,2,[3],definition,seed){RunId=RunId,RewardLevel=level,DungeonCleared=true};
    private static LocalDungeonDropCandidate Candidate(uint id=10,string script=Equipment)=>LocalDungeonDropCatalog.ParseEquipment(id,script,CommonHash);
    private static LocalDungeonPaidCardRewardCatalog Catalog(LocalDungeonDefinition definition,IEnumerable<LocalDungeonDropCandidate> candidates,
        string common="",string clear="")=>LocalDungeonPaidCardRewardCatalog.Parse(common.Length==0?Common:common,clear.Length==0?Clear:clear,CommonHash,ClearHash,candidates,[definition]);
    private static Task Malformed()
    {
        var definition=Definition();var candidate=Candidate();
        foreach(string common in new[]{Common.Replace("22 100 0",""),Common.Replace("22 100 0","22 100"),Common.Replace("22 100 0","22 0 0"),
            Common.Replace("22 100 0","22 100 100"),Common+"\n[gold drop ref table]\n22 100 0"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate],common:common));
        foreach(string clear in new[]{Clear.Replace("22 2620",""),Clear.Replace("22 2620","22 0"),Clear.Replace("22 2620","22 4294967296"),
            Clear.Replace("`default` 1 200 10000 0","`default` 2 200 10000 0"),Clear.Replace("`event` 1 200 9000 100","`event` 1 99 9000 100"),
            Clear.Replace("`event` 1 200 9000 100","`default` 1 200 9000 100"),Clear.Replace("1000000 1000000","1000000 1"),
            Clear.Replace("[gold card create rate]\n1","[gold card create rate]\n1.01"),Clear.Replace("[gold card create rate]\n1","[gold card create rate]\n0.00001"),
            Clear.Replace("1234 10000 1","1234 10000 0"),Clear+"\n[gold card cost table]\n22 2620"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate],clear:clear));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[]));Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate,candidate]));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate with {Grade=103}]));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate with {MinimumLevel=21}]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonPaidCardRewardCatalog.Parse(Common,Clear,"",ClearHash,[candidate],[definition]));
        return Task.CompletedTask;
    }
    private static Task StablePlan()
    {
        string ordinaryClear=Clear.Replace("`event` 1 200 9000 100","`event` 1 200 10000 0");
        var definition=Definition();var known=Candidate();var catalog=Catalog(definition,[known],clear:ordinaryClear);var run=Run(definition);
        Check.Equal(1,catalog.PoolCount);Check.Equal(0,catalog.UnsupportedCount);Check.Equal(2620U,catalog.Price(22));Check.Equal(11980U,catalog.Price(100));
        var plan=catalog.Plan(run,12);Check.Equal("LocalNormalPaid/v1",plan.Policy);Check.Equal(catalog.Hash,plan.ResourceHash);
        Check.True(plan.UnavailableReason is null);Check.Equal(2620U,plan.Cost);Check.Equal(0U,plan.Gold);Check.Equal(1,plan.Items.Length);
        var item=plan.Items.Single();Check.Equal(10U,item.Template.TemplateId);Check.Equal((ushort)45,item.Attributes.Durability);
        Check.Equal(119,item.Raw119.Length);Check.True(item.Raw119.All(value=>value==0));Check.True(item.Detail.IsEmpty&&!item.Detail.IsDefault);
        Check.True(item.Attributes.QualitySeed is >0 and <999999999);
        Check.Equal((uint)ReferenceDraw(run,12,catalog.Hash,4,999999998)+1,item.Attributes.QualitySeed);
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(Catalog(definition,[known],clear:ordinaryClear).Plan(run,12)));
        return Task.CompletedTask;
    }
    private static Task Unavailable()
    {
        string ordinaryClear=Clear.Replace("`event` 1 200 9000 100","`event` 1 200 10000 0");
        var definition=Definition();var known=Candidate();var unsupported=Candidate(11,Equipment.Replace("[creation rate]\n2","[creation rate]\n8")+"\n[random option]\n1");
        var catalog=Catalog(definition,[known,unsupported],clear:ordinaryClear);Check.Equal(new LocalDungeonPaidCardPoolInfo(2,10,1,8),catalog.PoolInfo(22,0));
        int grants=0,rejections=0;
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(definition,seed:seed);var plan=catalog.Plan(run,12);
            if(ReferenceDraw(run,12,catalog.Hash,3,10)<2){grants++;Check.True(plan.UnavailableReason is null);Check.Equal(10U,plan.Items.Single().Template.TemplateId);}
            else{rejections++;NoCharge(plan,"paid-card-unsupported-instance:11");}
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
        }
        Check.True(grants>0&&rejections>0);
        foreach(var excluded in new[]{known with {Grade=25},
            known with {Rarity=1},known with {CreationWeight=0}})
            NoCharge(Catalog(definition,[excluded],clear:ordinaryClear).Plan(Run(definition),12),"paid-card-empty-rarity-pool");
        NoCharge(Catalog(definition,[known],clear:ordinaryClear.Replace("[gold card create rate]\n1","[gold card create rate]\n0")).Plan(Run(definition),12),"paid-card-not-created");
        NoCharge(Catalog(definition,[known],clear:Clear.Replace("`event` 1 200 9000 100","`event` 1 200 10000 100")).Plan(Run(definition),12),"paid-card-group-source-unavailable");
        return Task.CompletedTask;
    }
    private static Task Identity()
    {
        var definition=Definition();var candidate=Candidate();var catalog=Catalog(definition,[candidate]);
        Check.Equal(100U,catalog.Profiles["event"].Single().SpecialGroup);
        Check.True(catalog.PreservedSpecialRules["cardslot specific reward table"].Contains("`fixture`"));
        foreach(string changed in new[]{Clear.Replace("9000 100","8999 100"),Clear.Replace("`fixture`","`other`"),
            Clear.Replace("[reward dungeon type list]\n0 8","[reward dungeon type list]\n0 9"),Clear+"\n[unused future rule]\n1"})
            Check.True(catalog.Hash!=Catalog(definition,[candidate],clear:changed).Hash);
        Check.True(catalog.Hash!=LocalDungeonPaidCardRewardCatalog.Parse(Common,Clear,ClearHash,CommonHash,[candidate],[definition]).Hash);
        Check.True(catalog.Hash!=Catalog(definition,[candidate with {Template=null}]).Hash);
        var run=Run(definition);
        foreach(var invalid in new[]{run with {RunId=Guid.Empty},run with {Definition=Definition(ClearHash)},run with {RewardLevel=101},
            run with {RewardLevel=0},run with {DungeonCleared=false},run with {Phase=LocalDungeonPhase.Loading}})
            Check.Throws<InvalidDataException>(()=>catalog.Plan(invalid,12));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run,0));Check.Throws<InvalidDataException>(()=>catalog.Price(101));
        return Task.CompletedTask;
    }
    private static Task NineColumnRarity()
    {
        var definition=Definition();
        var rare8=Candidate(10,Equipment.Replace("[rarity]\n0","[rarity]\n8",StringComparison.Ordinal));
        string normal=Clear.Replace("`event` 1 200 9000 100","`event` 1 200 10000 0",StringComparison.Ordinal);
        string nine=normal.Replace("1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004",
            "0 0 0 0 0 0 0 0 1000005",StringComparison.Ordinal);
        var catalog=Catalog(definition,[rare8],clear:nine);
        Check.Equal(new LocalDungeonPaidCardPoolInfo(1,2,1,0),catalog.PoolInfo(22,8));
        var plan=catalog.Plan(Run(definition),12);
        Check.True(plan.UnavailableReason is null);
        Check.Equal(10U,plan.Items.Single().Template.TemplateId);
        string eight=normal.Replace("1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004",
            "0 0 0 0 0 0 0 1000004",StringComparison.Ordinal);
        var legacy=Catalog(definition,[rare8 with {Rarity=7}],clear:eight);
        Check.Equal(new LocalDungeonPaidCardPoolInfo(1,2,1,0),legacy.PoolInfo(22,7));
        Check.Equal(10U,legacy.Plan(Run(definition),12).Items.Single().Template.TemplateId);
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[rare8],clear:eight));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[rare8],clear:
            nine.Replace("0 0 0 0 0 0 0 0 1000005","0 0 0 0 0 0 0 0 0 1000005",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[rare8],clear:
            nine.Replace("1000005","1000006",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private static void NoCharge(LocalDungeonPaidCardRewardPlan plan,string reason)
    {Check.Equal(reason,plan.UnavailableReason);Check.Equal(0U,plan.Cost);Check.Equal(0U,plan.Gold);Check.True(plan.Items.IsEmpty&&!plan.Items.IsDefault);}

    // The actual resource owner supplies one already-open provider and ordinary template owner.
    // This verifies the frozen export and high-level pools without rescanning the PVF directory.
    public static void ActualResources(PvfResourceProvider provider,LocalPvfItemTemplates items,LocalDungeonCatalog dungeons)
    {
        var definitions=dungeons.PreparedDefinitions();var catalog=new LocalDungeonPaidCardRewardCatalog(provider,items);
        Check.Throws<InvalidOperationException>(()=>_ = catalog.Hash);Check.Equal(8014,catalog.Prepare(definitions));
        Check.Equal(2564,catalog.PoolCount-catalog.UnsupportedCount);Check.Equal(5450,catalog.UnsupportedCount);
        Check.Equal(8,catalog.Profiles.Count);Check.Equal(6,catalog.Profiles["default"].Length);
        Check.Equal(2620U,catalog.Price(22));Check.Equal(11980U,catalog.Price(100));
        Check.Equal(new LocalDungeonPaidCardPoolInfo(130,65250,122,3000),catalog.PoolInfo(22,0));
        Check.Equal(new LocalDungeonPaidCardPoolInfo(130,63375,122,3000),catalog.PoolInfo(22,1));
        Check.Equal(new LocalDungeonPaidCardPoolInfo(136,27200,128,1600),catalog.PoolInfo(100,0));
        Check.Equal(new LocalDungeonPaidCardPoolInfo(137,20400,129,1200),catalog.PoolInfo(100,1));
        for(byte level=1;level<=100;level++){Check.Equal((uint)(120*level-20),catalog.Price(level));for(int rarity=0;rarity<8;rarity++)_ = catalog.PoolInfo(level,rarity);}
        var definition=definitions.First(row=>row.Id==3&&row.QuestConnections.IsEmpty);
        foreach(byte level in new byte[]{22,100})
        {
            bool granted=false;
            for(uint seed=0;seed<32;seed++)
            {
                var run=Run(definition,level,seed);var plan=catalog.Plan(run,12);
                Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
                if(plan.UnavailableReason is not null){Check.Equal(0U,plan.Cost);Check.Equal(0U,plan.Gold);Check.True(plan.Items.IsEmpty);continue;}
                granted=true;Check.Equal(catalog.Price(level),plan.Cost);Check.Equal(1,plan.Items.Length);
                Check.True(level==22?plan.Gold is >=164 and <=213:plan.Gold is >=1577 and <=1888);
                var item=plan.Items.Single();Check.Equal(119,item.Raw119.Length);Check.True(item.Detail.IsEmpty);Check.True(LocalItemRules.ValidTemplate(item.Template));
            }
            Check.True(granted,"Actual high-level ordinary pool must produce a supported frozen reward");
        }
        string hash=catalog.Hash;Check.Equal(8014,catalog.Prepare(definitions));Check.Equal(hash,catalog.Hash);
    }
    // Independent BinaryWriter encoding of the documented run/seed/level/weight/hash domain.
    // Source weight decisions are checked from this draw, never from a production-created expected item.
    private static ulong ReferenceDraw(LocalDungeonState run,uint weightedKills,string hash,uint counter,ulong upper)
    {
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
        {writer.Write(run.RunId.ToByteArray());writer.Write(run.Seed);writer.Write(run.RewardLevel);writer.Write(weightedKills);writer.Write(Convert.FromHexString(hash));}
        byte[] digest=SHA256.HashData(stream.ToArray()),input=new byte[36];digest.CopyTo(input,0);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(32),counter);ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
        Check.True(sample>=unchecked(0UL-upper)%upper,"Synthetic vectors must not require an additional rejection draw");return sample%upper;
    }
}
