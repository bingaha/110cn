using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalDungeonCardRewardCatalogTests
{
    private const string Common="""
        [gold drop ref table]
        1 40 0 5 200 13 200 400 0
        """;
    private const string Clear="""
        [dungeon difficulty gold drop bonusrate]
        1.02 1.3 1.4 1.6 2
        """;
    private const string CommonHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ClearHash="BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    // Independent precomputed SHA256 vectors bind the complete resource identities,
    // every normalized table row, multiplier and declared policy, not just selected fields.
    private const string ExpectedHash="FE3F1BB8B6D82C8CD08C1B58697AA9D16EB428967DCF248C83AA6734995B481E";
    private const string ActualHash="0F21F1CE5C82D12D039D12C9D75092FF77F47DB1985D70D05F6FE084081E4276";
    private static readonly Guid RunId=Guid.Parse("12345678-1234-5678-90ab-1234567890ab");

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Card gold strict level rows and normal multiplier reject malformed resources",Malformed);
        yield return("Card gold independent gold rounding and SHA variance vectors remain stable on retry",StablePlan);
        yield return("Card gold rejects incomplete runs missing weights unsupported levels and wallet overflow",RejectedPlans);
        yield return("Card gold rule identity binds raw resources all rows and declared normal policy",Identity);
        yield return("Native free-card resources select rarity eight only with nine-column thresholds",NativeRarityColumns);
    }
    private static LocalDungeonCardRewardCatalog Catalog(string common=Common,string clear=Clear)
        =>LocalDungeonCardRewardCatalog.Parse(common,clear,CommonHash,ClearHash);
    private static LocalDungeonState Run(byte level=5,uint seed=0)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=CommonHash};
        return new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3],definition,seed)
            {RunId=RunId,RewardLevel=level,DungeonCleared=true,
                Visited=System.Collections.Immutable.ImmutableHashSet.Create((room.X,room.Y))};
    }
    private static Task Malformed()
    {
        foreach(string common in new[]{"",Common+"\n[gold drop ref table]\n2 20 0",Common.Replace("5 200 13","5 200"),
            Common.Replace("5 200 13","1 200 13"),Common.Replace("5 200 13","0 200 13"),Common.Replace("5 200 13","256 200 13"),
            Common.Replace("5 200 13","5 0 13"),Common.Replace("5 200 13","5 -1 13"),Common.Replace("5 200 13","5 4294967296 13"),
            Common.Replace("5 200 13","5 200 -1"),Common.Replace("5 200 13","5 200 100"),Common.Replace("5 200 13","5 200 1.5")})
            Check.Throws<InvalidDataException>(()=>Catalog(common));
        foreach(string clear in new[]{"",Clear+"\n[dungeon difficulty gold drop bonusrate]\n1 1 1 1 1",
            Clear.Replace("1.02 1.3 1.4 1.6 2","1 1 1 1"),Clear.Replace("1.02 1.3 1.4 1.6 2","1 1 1 1 1 1"),
            Clear.Replace("1.02","0"),Clear.Replace("1.02","-1"),Clear.Replace("1.02","NaN"),Clear.Replace("1.02","1e2")})
            Check.Throws<InvalidDataException>(()=>Catalog(clear:clear));
        return Task.CompletedTask;
    }
    private static Task StablePlan()
    {
        var catalog=Catalog();Check.Equal(ExpectedHash,catalog.Hash);Check.Equal(3,catalog.Prepare());
        // Reconstructed reference solo order: floor(floor(40*.175*10/2*1.02)/2*1.02) = 17, with zero variance.
        Check.Equal((uint)17,catalog.Plan(Run(1),10).Gold);
        Check.Equal((uint)36,catalog.Plan(Run(200),2).Gold);
        var run=Run();var plan=catalog.Plan(run,12);
        Check.Equal("LocalInheritedGold/v1",plan.Policy);Check.Equal(ExpectedHash,plan.ResourceHash);
        Check.Equal(plan,catalog.Plan(run,12));Check.Equal(plan,Catalog().Plan(run,12));
        var amounts=Enumerable.Range(0,64).Select(seed=>catalog.Plan(Run(seed:(uint)seed),12).Gold).ToArray();
        Check.True(amounts.All(gold=>gold is >=94 and <=123));Check.True(amounts.Distinct().Count()>1);
        return Task.CompletedTask;
    }
    private static Task RejectedPlans()
    {
        var catalog=Catalog();var run=Run();
        foreach(var invalid in new[]{LocalDungeonState.Empty,run with {RunId=Guid.Empty},run with {Definition=null},
            run with {Phase=LocalDungeonPhase.Loading},run with {DungeonCleared=false},run with {RewardLevel=0},run with {RewardLevel=2},run with {RewardLevel=201}})
            Check.Throws<InvalidDataException>(()=>catalog.Plan(invalid,12));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run with {Definition=run.Definition! with {Difficulty=2}},12));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run,0));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run,uint.MaxValue));
        Check.Throws<InvalidDataException>(()=>Catalog(Common.Replace("5 200 13","5 1 0")).Plan(run,1));
        Check.Throws<InvalidDataException>(()=>Catalog(clear:Clear.Replace("1.02","79228162514264337593543950335")).Plan(run,uint.MaxValue));
        return Task.CompletedTask;
    }
    private static Task Identity()
    {
        var catalog=Catalog();
        Check.Equal(ExpectedHash,LocalDungeonCardRewardCatalog.Parse(Common,Clear,CommonHash.ToLowerInvariant(),ClearHash.ToLowerInvariant()).Hash);
        Check.True(ExpectedHash!=LocalDungeonCardRewardCatalog.Parse(Common,Clear,ClearHash,CommonHash).Hash);
        Check.True(ExpectedHash!=Catalog(Common.Replace("200 400 0","200 401 0")).Hash);
        Check.True(ExpectedHash!=Catalog(clear:Clear.Replace("1.6","1.7")).Hash);
        Check.True(ExpectedHash!=Catalog(clear:Clear.Replace("1.02","1.03")).Hash);
        foreach(string bad in new[]{"",CommonHash[..63],new string('G',64)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.Parse(Common,Clear,bad,ClearHash));
        Check.Equal((uint)17,catalog.Plan(Run(1),10).Gold);
        return Task.CompletedTask;
    }
    private static Task NativeRarityColumns()
    {
        const string clear="""
            [dungeon difficulty gold drop bonusrate]
            1.02 1.3 1.4 1.6 2
            [dungeon difficulty drop bonusrate]
            1 1 1 1 1
            [drop item type prob]
            0 10000 0 0
            [drop prob count]
            1
            [drop prob]
            `default` 1 5 10000 0
            [basis of rarity dicision]
            0 0 0 0 0 0 0 0 1000005
            [item drop ref table]
            1 10 10
            """;
        const string equipment="""
            [grade]
            5
            [rarity]
            8
            [creation rate]
            1
            [minimum level]
            1
            [equipment type]
            `[weapon]` 18
            [attach type]
            `[free]`
            [usable job]
            `[all]`
            [durability]
            45
            """;
        var rare8=LocalDungeonDropCatalog.ParseEquipment(10,equipment,CommonHash);
        var catalog=LocalDungeonCardRewardCatalog.ParseNative(Common,clear,CommonHash,ClearHash,[rare8]);
        var plan=catalog.Plan(Run(1),12);
        Check.Equal(1,plan.Items.Length);
        Check.Equal(10U,plan.Items[0].Template.TemplateId);
        Check.True(catalog.Hash!=LocalDungeonCardRewardCatalog.ParseNative(Common,
            clear.Replace("1000005","1000004",StringComparison.Ordinal),CommonHash,ClearHash,[rare8]).Hash);
        string legacy=clear.Replace("0 0 0 0 0 0 0 0 1000005","0 0 0 0 0 0 0 1000004",StringComparison.Ordinal);
        var legacyCatalog=LocalDungeonCardRewardCatalog.ParseNative(Common,legacy,CommonHash,ClearHash,
            [rare8 with {Rarity=7}]);
        Check.Equal(10U,legacyCatalog.Plan(Run(1),12).Items.Single().Template.TemplateId);
        var hidden=LocalDungeonCardRewardCatalog.ParseNative(Common,legacy,CommonHash,ClearHash,[rare8]);
        Check.True(hidden.Plan(Run(1),12).Items.IsDefaultOrEmpty);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.ParseNative(Common,
            clear.Replace("0 0 0 0 0 0 0 0 1000005","0 0 0 0 0 0 0 0 0 1000005",StringComparison.Ordinal),
            CommonHash,ClearHash,[rare8]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.ParseNative(Common,
            clear.Replace("1000005","1000006",StringComparison.Ordinal),
            CommonHash,ClearHash,[rare8]));
        return Task.CompletedTask;
    }

    // Called by the Full resource case with its already-open shared provider.
    // No independent PVF load, runtime owner, player database or client is required.
    public static void ActualResources(PvfResourceProvider provider)
    {
        var catalog=new LocalDungeonCardRewardCatalog(provider);
        Check.Throws<InvalidOperationException>(()=>_ = catalog.Hash);
        Check.Throws<InvalidOperationException>(()=>catalog.Plan(Run(),12));
        Check.Equal("DD7A6F1AE456C832A0F0E391AB1FB0242AC513A0AD80559BAE49EC509839A5D4",provider.Probe("etc/itemdropinfo_common.etc").Sha256);
        Check.Equal("84F3144187DE2323CCD2CB64A5BA5FB8396E2645F7160B7AA9EE33804EFD169E",provider.Probe("etc/itemdropinfo_clearreward.etc").Sha256);
        Check.Equal(200,catalog.Prepare());Check.Equal(ActualHash,catalog.Hash);
        Check.Equal(200,catalog.Prepare());Check.Equal(ActualHash,catalog.Hash);
        var plan=catalog.Plan(Run(1),10);
        // Independent v2 source/seed reconstruction gives piece5 and variance-10 for this level1 run.
        Check.Equal(4U,plan.Gold);Check.Equal(plan,catalog.Plan(Run(1),10));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(201),10));
    }
}
