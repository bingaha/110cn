using MySqlConnector;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CashOrdinaryPurchaseTests
{
    internal const uint Sku=700301,Source=820101;
    internal const string Definition="[name]\n`Synthetic intact ordinary source`\n[stackable type]\n`[etc]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[stack limit]\n3\n[usable period]\n7\n";
    internal const string NpcMaterials="[need material]\n10 2\n3166 3\n[/need material]\n";
    internal const string NpcDaily="[daily purchase limit]\n`account` 1\n";
    internal const string NpcMonthly="[purchase limit]\n`account` `monthly` 20\n";
    internal static LocalItemTemplate Template=>SourceTemplate(Definition);
    private static LocalItemTemplate SourceTemplate(string definition)=>LocalPvfGiftItemTemplates.Parse(Source,false,definition,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(definition))));
    internal sealed class Items(string? definition=null):ILocalItemTemplates
    {
        private readonly CommerceIntegrationTests.Items _other=new();
        public LocalItemTemplate? Get(uint id)=>id==Source?SourceTemplate(definition??Definition):_other.Get(id);
    }
    internal static LocalCommerceCatalog Catalog(string row="700301 820101 5 0 0 7 `intact source` 0 0",string policy="",string? definition=null,string bonus="",string coupon="",uint source=Source,string section="item")
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]+="\n["+section+"]\n"+row+"\n[/"+section+"]\n"+policy;
            texts["stackable/ordinary-cash.stk"]=definition??Definition;
            ((Dictionary<long,string>)indices["stackable"])[source]="stackable/ordinary-cash.stk";
            texts["etc/chn_cerashop_multibonus.etc"]=bonus;texts["etc/chn_coupon.etc"]=coupon;
        });
    private static LocalCharacter Character=>new(1,0,"test",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Ordinary cash MySQL cart rollback complete lifetime stacking replay and reconnect",CommerceIntegrationTests.OrdinaryCashStorage);
        yield return("Ordinary cash MySQL purchase ignores NPC material fees and counters while retaining complete source and replay",CommerceIntegrationTests.OrdinaryNpcMetadataStorage);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Happy points box credit and mixed CERA checkout",CommerceIntegrationTests.HappyPointsCheckout);
        yield return("Ordinary cash acquisition qualifies native rows without a use handler and retains all purchase exclusions",Resources);
        yield return("Ordinary cash source NPC purchase metadata requires complete materials and one verified account policy",NpcMetadata);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual ordinary cash fifty SKUs purchase captured pet requests NPC and avatar sources using CERA",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var offer=catalog.ResolveCash(Character,Sku);
        Check.Equal(Source,offer.TemplateId);Check.Equal(5u,offer.Count);Check.Equal(7u,offer.Cera);
        Check.True(catalog.TemplateIds.Contains(Source));Check.True(catalog.FindGiftBox(Source) is null);
        Check.Equal(604800u,Template.RelativeLifetimeSeconds);
        Check.Equal(Source,Catalog(row:"700302 820101 2 0 0 9 `other SKU` 0 0").ResolveCash(Character,700302).TemplateId);
        Check.Equal(7u,Catalog(policy:"[discount list]\n700301 9\n[/discount list]\n").ResolveCash(Character,Sku).Cera);
        foreach(string row in new[]{"700301 820101 0 0 0 7 `x` 0 0","700301 820101 5 1 0 7 `x` 0 0",
            "700301 820101 5 0 1 7 `x` 0 0","700301 820101 5 0 0 0 `x` 0 0","700301 820101 5 0 0 7 `x` 99 0",
            "700301 820101 5 0 0 7 `x` 0 70052"})Check.Throws<InvalidDataException>(()=>Catalog(row:row).ResolveCash(Character,Sku));
        foreach(int flag in new[]{1,2})Check.Equal(7u,Catalog(row:$"700301 820101 5 0 0 7 `x` {flag} 0").ResolveCash(Character,Sku).Cera);
        foreach(string kind in new[]{"town and dungeon","equipment effect"})
        {
            string definition=Definition.Replace("`[etc]` 0","`["+kind+"]` 0");
            Check.Equal(Source,Catalog(definition:definition).ResolveCash(Character,Sku).TemplateId);
            Check.Throws<InvalidDataException>(()=>Catalog(definition:definition.Replace("`["+kind+"]` 0","`["+kind+"]` 1")).ResolveCash(Character,Sku));
        }
        foreach(string policy in new[]{"[buy restrict item]\n99 700301 101 1 1\n[/buy restrict item]\n",
            "[discount list]\n700301 6\n[/discount list]\n","[discount list]\n700301 9\n700301 9\n[/discount list]\n","[buy only cera point]\n820101\n[/buy only cera point]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(policy:policy).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(bonus:"700301 10 1").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(coupon:"[coupon]\n1 2 700301\n[/coupon]").ResolveCash(Character,Sku));
        foreach(string extra in new[]{"[daily purchase limit]\n1\n","[purchase limit monthly]\n20\n","[avatar gift type]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition:Definition+extra).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(row:"700301 820101 1 0 0 7 `x` 0 0\n700301 820101 1 0 0 7 `x` 0 0"));
        Check.Throws<InvalidDataException>(()=>Catalog(row:"700301 820101 truncated"));
        // Display templates in item-etc never become ordinary purchases by matching [etc] alone.
        var service=CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]+="\n[item etc]\n700303 820101 1 0 0 7 `display` 0 0\n[/item etc]\n";
            texts["stackable/ordinary-cash.stk"]=Definition;((Dictionary<long,string>)indices["stackable"])[Source]="stackable/ordinary-cash.stk";
        });
        Check.Throws<InvalidDataException>(()=>service.ResolveCash(Character,700303));
        return Task.CompletedTask;
    }
    private static Task NpcMetadata()
    {
        foreach(string policy in new[]{NpcDaily,NpcMonthly,NpcMonthly+"[/purchase limit]\n",
            "[daily purchase limit]\n`account` 2147483647\n","[purchase limit]\n`account` `monthly` 3\n"})
        {
            var catalog=Catalog(definition:Definition+NpcMaterials+policy);
            var offer=catalog.ResolveCash(Character,Sku);
            Check.Equal(7u,offer.Cera);Check.Equal(5u,offer.Count);Check.Equal(Source,offer.TemplateId);
            Check.Equal(0u,offer.AccountRestriction);Check.Equal(0u,offer.AccountLimit);
            Check.Equal(0u,offer.CharacterRestriction);Check.Equal(0u,offer.CharacterDailyLimit);
            Check.True(!catalog.CashPurchaseLimits.ContainsKey(Source)&&!catalog.CharacterCashPurchaseLimits.ContainsKey(Source));
        }
        Check.Equal(820102u,Catalog(row:"700302 820102 2 0 0 9 `other source` 0 0",source:820102,
            definition:Definition+"[need material]\n27 4\n28 5\n[/need material]\n"+NpcMonthly).ResolveCash(Character,700302).TemplateId);
        string material=Definition.Replace("`[etc]` 0","`[material]` 0");
        foreach(string policy in new[]{NpcDaily,NpcMonthly})
            Check.Equal(820102u,Catalog(row:"700302 820102 2 0 0 9 `other material` 0 0",source:820102,section:"item etc",
                definition:material+NpcMaterials+policy).ResolveCash(Character,700302).TemplateId);
        foreach(string definition in new[]{material,material+NpcMaterials,material+NpcDaily,
            material+NpcMaterials+"[daily purchase limit]\n`account` 0\n",material+NpcMaterials+NpcDaily+NpcMonthly,
            Definition+NpcMaterials+NpcDaily,material.Replace("`[material]` 0","`[material]` 1")+NpcMaterials+NpcDaily})
            Check.Throws<InvalidDataException>(()=>Catalog(section:"item etc",definition:definition).ResolveCash(Character,Sku));
        foreach(string policy in new[]{"[daily purchase limit]\n1\n","[daily purchase limit]\n`character` 1\n",
            "[daily purchase limit]\n`server` 1\n","[daily purchase limit]\n`account` 0\n",
            "[daily purchase limit]\n`account` -1\n","[daily purchase limit]\n`account` 2147483648\n",
            "[daily purchase limit]\n`account` 1 2\n","[purchase limit]\n`account` `daily` 1\n",
            "[purchase limit]\n`account` `weekly` 20\n","[purchase limit]\n`account` `monthly` 0\n",
            "[purchase limit]\n`account` `monthly` 2147483648\n","[purchase limit]\n`account` `monthly`\n",
            NpcDaily+NpcDaily,NpcMonthly+NpcMonthly,NpcDaily+NpcMonthly,NpcDaily+"[/purchase limit]\n",
            NpcMonthly+"[/purchase limit]\n[/purchase limit]\n",NpcMonthly+"[grade]\n1\n[/purchase limit]\n",
            "[purchase limit monthly]\n20\n",NpcDaily+"[buy limit]\n1\n",NpcDaily+"[usable from]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition:Definition+NpcMaterials+policy).ResolveCash(Character,Sku));
        foreach(string materials in new[]{"","[need material]\n10 2\n","[/need material]\n",
            "[need material]\n[/need material]\n","[need material]\n10 2 3166\n[/need material]\n",
            "[need material]\n0 2\n[/need material]\n","[need material]\n10 0\n[/need material]\n",
            "[need material]\n2147483648 2\n[/need material]\n","[need material]\n10 2147483648\n[/need material]\n",
            "[need material]\n10 -2\n[/need material]\n","[need material]\n10 two\n[/need material]\n",
            "[need material]\n10 2\n10 3\n[/need material]\n",NpcMaterials+NpcMaterials,
            "[need material]\n10 2\n[grade]\n1\n[/need material]\n","[need material]\n10 2\n[/need material]\ntrailing\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition:Definition+materials+NpcDaily).ResolveCash(Character,Sku));
        return Task.CompletedTask;
    }
    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(catalog.NpcPurchaseTemplates);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);items.Prepare(catalog.TemplateIds);
        uint[] skus=[100014,100015,100016,100017,102617,102618,102619,102620,104413,105127,100018,100019,100020,100021,105494,105592,
            105955,105956,105957,105958,103660,105511,100033,100044,105313,105314,105738,105737,105001,105002,105003,105004,105005,
            100981,103938,103939,103940,103941,103818,105739,105740,100613,102035,102036,102037,102038,105743,105742,105301,105744];
        var now=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.FromHours(8));
        string shop=provider.ReadCommerceText("etc/(r)cerashop.etc");
        var resources=new CommerceResourceTexts(provider);
        foreach(uint sku in skus)
        {
            LocalCashOffer offer;
            try{offer=catalog.ResolveCash(Character,sku);}catch(Exception ex){throw new InvalidDataException("Actual ordinary cash SKU "+sku+" was rejected",ex);}
            var source=items.Get(offer.TemplateId)!;Check.True(source is not null);
            string sourcePath=resources.Resolve("stackable",offer.TemplateId);
            var complete=LocalPvfGiftItemTemplates.Parse(offer.TemplateId,false,resources.Text(sourcePath),resources.Hash(sourcePath));
            Check.True(LocalItemRules.SameBoxSourceTemplate(complete,source!));Check.Equal(complete.ResourceHash,source!.ResourceHash);
            var row=System.Text.RegularExpressions.Regex.Match(shop,@"(?<!\d)"+sku+@"\s+(\d+)\s+(\d+)\s+0\s+0\s+(\d+)\s+`[^`]*`\s+[012]\s+0(?:\s|$)");
            Check.True(row.Success,"Independent actual purchase row missing: "+sku);
            Check.Equal(uint.Parse(row.Groups[1].Value),offer.TemplateId);Check.Equal(uint.Parse(row.Groups[2].Value),offer.Count);Check.Equal(uint.Parse(row.Groups[3].Value),offer.Cera);
            var grant=LocalGiftBoxRules.Grant(source!,offer.Count,now);Check.Equal(offer.Count,grant.Count);Check.Equal(119,grant.Raw119.Length);
            Check.Equal(LocalItemKind.Stackable,grant.Template.Kind);Check.True(LocalItemRules.ValidTemplate(grant.Template));
        }
        Check.Equal(50,skus.Distinct().Count());
        // Coupon26 replaces the ordinary five-box SKU102036 with101662. The catalog
        // publishes its complete coupon qualification; the executor requires that source.
        var couponOffer=catalog.ResolveCash(Character,101662);
        Check.Equal(102036u,couponOffer.OriginalCommodity);
        Check.True(couponOffer.RequiredCouponTemplates.Select(source=>source.TemplateId).Contains(2683473u));
        foreach(var expected in new[]{(Sku:103818u,Source:490700411u,Count:1u,Cera:3000u),
            (Sku:105739u,Source:490706389u,Count:10u,Cera:5000u),(Sku:105740u,Source:490706389u,Count:1u,Cera:500u),
            (Sku:100613u,Source:2681594u,Count:1u,Cera:12800u),
            (Sku:102035u,Source:2660834u,Count:1u,Cera:290u),(Sku:102036u,Source:2660834u,Count:5u,Cera:1160u),
            (Sku:102037u,Source:2660452u,Count:1u,Cera:1900u),(Sku:102038u,Source:2660452u,Count:5u,Cera:7600u),
            (Sku:105743u,Source:490706391u,Count:1u,Cera:2850u),(Sku:105742u,Source:490706391u,Count:5u,Cera:11400u)})
        {
            var offer=catalog.ResolveCash(Character,expected.Sku);Check.Equal(expected.Source,offer.TemplateId);
            Check.Equal(expected.Count,offer.Count);Check.Equal(expected.Cera,offer.Cera);
            Check.Equal(0u,offer.AccountRestriction);Check.Equal(0u,offer.CharacterRestriction);
            Check.Equal(expected.Source,items.Get(expected.Source)!.TemplateId);
        }
        await CommerceIntegrationTests.ActualOrdinaryNpcMetadataStorage(catalog,items,now);
        await CommerceIntegrationTests.ActualPetConsumableStorage(catalog,items,now);
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task OrdinaryNpcMetadataStorage()
    {
        foreach(var policy in new[]{(Name:"daily",Text:CashOrdinaryPurchaseTests.NpcDaily),
            (Name:"monthly",Text:CashOrdinaryPurchaseTests.NpcMonthly)})
        {
            await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
            var store=(await path.OpenStoreAsync());
            string definition=CashOrdinaryPurchaseTests.Definition+CashOrdinaryPurchaseTests.NpcMaterials+policy.Text;
            var catalog=CashOrdinaryPurchaseTests.Catalog(definition:definition);var items=new CashOrdinaryPurchaseTests.Items(definition);
            var now=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.FromHours(8));
            await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,
                new LocalEntryExecutor(store,new Characters()),clock:()=>now));await Enter(owner);
            var before=await store.ReadAssetsAsync(Account(owner),default);
            Check.True(LocalItemRules.All(before).All(row=>row.Template.TemplateId is not (10 or 3166)));
            // Five C64 bundles exceed both the source's daily1 and monthly20 NPC quotas.
            // Materials are absent, so a C21 material charge would make the first purchase fail.
            for(ushort sequence=801;sequence<=805;sequence++)
                Check.Equal(LocalCommerceStatus.CashBought,(await Run(owner,new LocalCashBuyCommand(sequence,CashOrdinaryPurchaseTests.Sku))).Result);
            var saved=await store.ReadAssetsAsync(Account(owner),default);
            Check.Equal(15L,saved.Cera);Check.Equal(before.Gold,saved.Gold);
            var sources=LocalItemRules.All(saved).Where(row=>row.Template.TemplateId==CashOrdinaryPurchaseTests.Source).ToArray();
            Check.Equal(25L,sources.Sum(row=>(long)row.Count));Check.Equal(9,sources.Length);
            Check.True(sources.All(row=>row.Raw119.Length==119&&row.Detail.IsDefaultOrEmpty&&row.InstanceId!=Guid.Empty
                &&row.Attributes.ExpiresAt==now.AddDays(7).ToUnixTimeSeconds()));
            Check.True(LocalItemRules.All(saved).All(row=>row.Template.TemplateId is not (10 or 3166)));
            Check.True(LocalFateExchangeRules.Same(before.Exchange,saved.Exchange));
            Check.True(before.CashPurchases.OrderBy(row=>row.Key).SequenceEqual(saved.CashPurchases.OrderBy(row=>row.Key)));
            Check.Equal(0,Account(owner).Selected!.Gameplay.CharacterCashPurchases.Count);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashBuyCommand(805,CashOrdinaryPurchaseTests.Sku))).Result);
            Check.True(LocalItemRules.SameAssets(saved,await store.ReadAssetsAsync(Account(owner),default)));
        }
    }
    internal static async Task ActualOrdinaryNpcMetadataStorage(LocalCommerceCatalog catalog,ILocalItemTemplates items,DateTimeOffset now)
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=100000,asset_revision=asset_revision+1");
        var store=(await path.OpenStoreAsync());
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,
            new LocalEntryExecutor(store,new Characters()),clock:()=>now));await Enter(owner);
        var before=await store.ReadAssetsAsync(Account(owner),default);
        Check.True(LocalItemRules.All(before).All(row=>row.Template.TemplateId is not (490705400 or 490016826)));
        var command=new LocalCashBuyCommand(806,ImmutableArray.Create(103818u,105739u,105740u));
        var bought=await Run(owner,command);Check.Equal(LocalCommerceStatus.CashBought,bought.Result);
        var saved=await store.ReadAssetsAsync(Account(owner),default);Check.Equal(91500L,saved.Cera);Check.Equal(before.Gold,saved.Gold);
        var rows=LocalItemRules.All(saved);
        Check.Equal(1L,rows.Where(row=>row.Template.TemplateId==490700411).Sum(row=>(long)row.Count));
        Check.Equal(11L,rows.Where(row=>row.Template.TemplateId==490706389).Sum(row=>(long)row.Count));
        Check.True(rows.All(row=>row.Template.TemplateId is 490700411 or 490706389));
        Check.True(rows.All(row=>row.Raw119.Length==119&&row.Detail.IsDefaultOrEmpty&&row.InstanceId!=Guid.Empty));
        Check.True(LocalFateExchangeRules.Same(before.Exchange,saved.Exchange));
        Check.True(before.CashPurchases.OrderBy(row=>row.Key).SequenceEqual(saved.CashPurchases.OrderBy(row=>row.Key)));
        Check.Equal(0,Account(owner).Selected!.Gameplay.CharacterCashPurchases.Count);
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);
        Check.True(LocalItemRules.SameAssets(saved,await store.ReadAssetsAsync(Account(owner),default)));
        Check.True(rows.All(row=>row.Template.TemplateId is not (490701321 or 10015553)));
        var avatarCommand=new LocalCashBuyCommand(807,ImmutableArray.Create(100613u,102035u,102036u));
        Check.Equal(LocalCommerceStatus.CashBought,(await Run(owner,avatarCommand)).Result);
        var avatarSaved=await store.ReadAssetsAsync(Account(owner),default);Check.Equal(77250L,avatarSaved.Cera);Check.Equal(before.Gold,avatarSaved.Gold);
        var avatarRows=LocalItemRules.All(avatarSaved).Where(row=>row.Template.TemplateId is 2681594 or 2660834).ToArray();
        Check.Equal(1L,avatarRows.Where(row=>row.Template.TemplateId==2681594).Sum(row=>(long)row.Count));
        Check.Equal(6L,avatarRows.Where(row=>row.Template.TemplateId==2660834).Sum(row=>(long)row.Count));
        Check.True(avatarRows.All(row=>row.Raw119.Length==119&&row.Detail.IsDefaultOrEmpty&&row.InstanceId!=Guid.Empty&&row.Attributes.ExpiresAt is null));
        Check.True(LocalFateExchangeRules.Same(before.Exchange,avatarSaved.Exchange));
        Check.True(before.CashPurchases.OrderBy(row=>row.Key).SequenceEqual(avatarSaved.CashPurchases.OrderBy(row=>row.Key)));
        Check.Equal(0,Account(owner).Selected!.Gameplay.CharacterCashPurchases.Count);
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,avatarCommand)).Result);
        Check.True(LocalItemRules.SameAssets(avatarSaved,await store.ReadAssetsAsync(Account(owner),default)));
    }
    internal static async Task OrdinaryCashStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());
        var catalog=CashOrdinaryPurchaseTests.Catalog();var items=new CashOrdinaryPurchaseTests.Items();
        var now=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.FromHours(8));
        GameSession MakeOwner()=>new(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now));
        await using var owner=MakeOwner();await Enter(owner);
        var before=await store.ReadAssetsAsync(Account(owner),default);
        var bad=await Run(owner,new LocalCashBuyCommand(701,ImmutableArray.Create(CashOrdinaryPurchaseTests.Sku,799999u)));
        Check.Equal(LocalCommerceStatus.Rejected,bad.Result);Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
        Sql(path,"CREATE TRIGGER reject_ordinary_cash BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ordinary cash rollback'");
        var command=new LocalCashBuyCommand(702,CashOrdinaryPurchaseTests.Sku);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,command)).Result);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
        Sql(path,"DROP TRIGGER reject_ordinary_cash");
        var bought=await Run(owner,command);Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(43L,bought.Assets!.Cera);
        var sources=LocalItemRules.All(bought.Assets).Where(row=>row.Template.TemplateId==CashOrdinaryPurchaseTests.Source).ToArray();
        Check.Equal(2,sources.Length);Check.Equal(5L,sources.Sum(row=>(long)row.Count));
        Check.True(sources.All(row=>row.Attributes.ExpiresAt==now.AddDays(7).ToUnixTimeSeconds()&&row.InstanceId!=Guid.Empty));
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);
        await owner.DisposeAsync();await using var reconnect=MakeOwner();await Enter(reconnect);
        var restored=await store.ReadAssetsAsync(Account(reconnect),default);Check.Equal(43L,restored.Cera);
        foreach(var source in sources)
        {
            var saved=LocalItemRules.All(restored).Single(row=>row.InstanceId==source.InstanceId);
            Check.Equal(source.Count,saved.Count);Check.Equal(source.Attributes,saved.Attributes);Check.Bytes(source.Raw119.ToArray(),saved.Raw119.ToArray());
        }
    }
}
