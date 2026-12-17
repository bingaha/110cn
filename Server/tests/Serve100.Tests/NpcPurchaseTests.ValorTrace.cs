using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class NpcPurchaseTests
{
    private static Task ValorTraceShop()=>ValorTraceShop(useMySql:false);
    private static Task ValorTraceShopMySql()=>ValorTraceShop(useMySql:true);

    private static async Task ValorTraceShop(bool useMySql)
    {
        const string page = "[NPC]\n1\n[type]\n`[etc shop]`\n[sell info]\n[item list]\n13\n[/item list]\n[/sell info]\n";
        const string material = "[stackable type]\n`[material]` 1\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
        LocalCommerceCatalog? catalog = null, medalOnly = null;
        _ = CommerceTests.FixtureCatalog(prepare:false, change:(texts,indices) =>
        {
            texts["npc/local.npc"] = "[role]\n`[limit trading system]` 0\n[/role]\n";
            texts["itemshop/local.shp"] = page;
            texts["stackable/local.stk"] = material + "[weekly delete item]\n4\n";
            texts["stackable/medal.stk"] = material + "[need material]\n10 1\n[/need material]\n";
            texts["stackable/goods.stk"] = material + "[need material]\n12 2\n[/need material]\n[purchase limit]\n`account` `weekly` 2\n[/purchase limit]\n";
            ((Dictionary<long,string>)indices["stackable"])[12] = "stackable/medal.stk";
            ((Dictionary<long,string>)indices["stackable"])[13] = "stackable/goods.stk";
            texts["etc/limittradingsystem.cos"] = """
                [limit trading system]
                    [trader]
                        [no] 1
                        [npc index list] 1
                        [tradable item list]
                            [item]
                                [trade item] 10
                                [trade target item] 12
                                [selling price] 75000
                                [shop index] 2
                                [icon img index] 44
                            [/item]
                        [/tradable item list]
                        [weekly character tradable count] -1
                        [weekly total item tradable count] 180
                        [weekly total gold tradable count] 60
                    [/trader]
                [/limit trading system]
                """;
            var medalOnlyTexts = new Dictionary<string,string>(texts);
            medalOnlyTexts["etc/limittradingsystem.cos"] = medalOnlyTexts["etc/limittradingsystem.cos"].Replace("75000","0");
            medalOnly = LocalCommerceCatalog.Parse(medalOnlyTexts, indices, ResourceBudgetPolicy.Client110);
            medalOnly.Prepare();
            var client = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
            client.Prepare();
            catalog = client;
            var character = new LocalCharacter(1,0,"test",0,1,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
            var medal = client.ResolveNpc(character,1,uint.MaxValue,12);
            Check.Equal(4,medal.Purchase!.Payments.Single().Template.WeeklyDeletionDay!.Value);
            Check.Equal(180u,medal.Purchase.Limit!.Count);
            var product = client.ResolveNpc(character,1,2,13);
            Check.Equal(new LocalNpcMaterialCost(12,2),product.Materials.Single());
            Check.Equal(DayOfWeek.Thursday,product.Purchase!.Limit!.WeeklyReset!.Value);
            Check.Throws<InvalidDataException>(()=>client.ResolveNpc(character,2,uint.MaxValue,12));
        });
        var ready = catalog ?? throw new InvalidOperationException("Valor trace fixture did not prepare");
        var now = DateTimeOffset.UtcNow;
        await using var fixture = useMySql ? await QuestCinematicTests.Fixture.CreateMySql()
            : await QuestCinematicTests.Fixture.Create("valor-trace");
        await fixture.Position(38,0,100,100);
        var medalOffer = ready.ResolveNpc(fixture.Account.Selected!,1,uint.MaxValue,12);
        var seeded = LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,[],
            [LocalGiftBoxRules.Grant(medalOffer.Purchase!.Payments.Single().Template,40,now)],new());
        using (var seed = await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,seeded,default))
        {
            seed.Commit();
            fixture.Account = seed.ProposedAccount;
            fixture.Assets = seed.ProposedAssets;
        }
        var executor = new LocalCommerceExecutor(fixture.AssetsStore,ready,new Items(medalOffer),new FoundationExecutor(),clock:()=>now);
        var purchase = await executor.ExecuteAsync(new LocalNpcBuyCommand(40,12,5,1,uint.MaxValue),fixture.Context(),default);
        using (var buying = purchase.Prepared ?? throw new InvalidOperationException("Valor trace purchase did not prepare: "+(purchase.Outcome as LocalCommerceOutcome)?.Reason))
        {
            Check.True(buying.Commit() is null);
            var purchased = (LocalCommerceOutcome)buying.Success.Outcome!;
            fixture.Account = purchased.Account;
            fixture.Assets = purchased.Assets!;
        }
        var counts = ready.ValorTraceTrade!.Counts(fixture.Assets,now);
        Check.Equal((ushort)5,counts.MedalsUsed);
        Check.Equal((ushort)0,counts.GoldUsed);
        var source = LocalItemRules.All(fixture.Assets).Single(item=>item.Template.TemplateId==10);
        Check.Equal(35u,source.Count);
        long gold = fixture.Assets.Gold;
        var sale = new LocalSellCommand(41,1,uint.MaxValue,[new(0,source.Slot,4)]);
        // A zero price is medal-only. It must not fall back to ordinary NPC sale.
        Check.True(medalOnly!.ValorTraceTrade!.IsGoldExchange(fixture.Assets,sale with { Shop=2 }));
        Check.Throws<InvalidDataException>(() => LocalValorTraceTrade.PlanGold(fixture.Account,fixture.Assets,
            new(sale,now,null),medalOnly));
        Check.Equal(12u,medalOnly.ResolveNpc(fixture.Account.Selected!,1,uint.MaxValue,12).TemplateId);
        var effect = await executor.ExecuteAsync(sale,fixture.Context(),default);
        using var prepared = effect.Prepared ?? throw new InvalidOperationException("Valor trace sale did not prepare: "+(effect.Outcome as LocalCommerceOutcome)?.Reason);
        Check.True(prepared.Commit() is null);
        var sold = (LocalCommerceOutcome)prepared.Success.Outcome!;
        Check.Equal(LocalCommerceStatus.Sold,sold.Result);
        Check.Equal(gold+300000,sold.Assets!.Gold);
        Check.Equal((ushort)4,sold.ValorTraceCounts!.GoldUsed);
        Check.Equal((ushort)5,sold.ValorTraceCounts.MedalsUsed);
        Check.Equal(31u,LocalItemRules.All(sold.Assets).Single(item=>item.Template.TemplateId==10).Count);
        Check.True(LocalItemRules.SameAssets(sold.Assets,await fixture.AssetsStore.ReadAssetsAsync(sold.Account,default)));
        fixture.Account = sold.Account;
        fixture.Assets = sold.Assets;

        // 实机坑点回归：客户端 UI 0x18e 打开过任意 NPC 商店后，C22 会携带残留 ShopId（如本 NPC 奖章商店 2 或赛丽亚商店 15）而非 uint.MaxValue；
        // 必须仍路由至光迹兑金并正常加金币与计入周限额，严禁跌落普通出售按 0 金币吞材料！
        foreach (uint residualShop in new uint[] { 2u, 15u })
        {
            long beforeResidualGold = fixture.Assets.Gold;
            ushort beforeResidualUsed = ready.ValorTraceTrade.Counts(fixture.Assets, now).GoldUsed;
            uint beforeResidualCount = LocalItemRules.All(fixture.Assets).Single(item => item.Template.TemplateId == 10).Count;
            var residualSale = new LocalSellCommand(checked((ushort)(42 + residualShop)), 1, residualShop, [new(0, source.Slot, 2)]);
            var residualEffect = await executor.ExecuteAsync(residualSale, fixture.Context(), default);
            using var residualPrepared = residualEffect.Prepared
                ?? throw new InvalidOperationException($"Residual-shop ({residualShop}) valor trace sale failed: {(residualEffect.Outcome as LocalCommerceOutcome)?.Reason}");
            Check.True(residualPrepared.Commit() is null);
            var residualSold = (LocalCommerceOutcome)residualPrepared.Success.Outcome!;
            Check.Equal(LocalCommerceStatus.Sold, residualSold.Result);
            Check.Equal(beforeResidualGold + 150000, residualSold.Assets!.Gold);
            Check.Equal(checked((ushort)(beforeResidualUsed + 2)), residualSold.ValorTraceCounts!.GoldUsed);
            Check.Equal(beforeResidualCount - 2, LocalItemRules.All(residualSold.Assets).Single(item => item.Template.TemplateId == 10).Count);
            fixture.Account = residualSold.Account;
            fixture.Assets = residualSold.Assets;
        }

        // 无期限（ExpiresAt == null）勇者光迹同样允许兑金，已过期光迹拒绝
        var timelessTrace = LocalItemRules.All(fixture.Assets).Single(item => item.Template.TemplateId == 10) with
        {
            Attributes = new LocalItemAttributes(0, 0)
        };
        var timelessAssets = LocalItemRules.WithItems(fixture.Assets,
            LocalItemRules.All(fixture.Assets).Select(item => item.InstanceId == timelessTrace.InstanceId ? timelessTrace : item));
        var timelessPlan = LocalValorTraceTrade.PlanGold(fixture.Account, timelessAssets,
            new(new LocalSellCommand(60, 1, 2, [new(0, timelessTrace.Slot, 1)]), now, null), ready);
        Check.Equal(timelessAssets.Gold + 75000, timelessPlan.Assets.Gold);
        var expiredTrace = timelessTrace with { Attributes = new LocalItemAttributes(0, 0) { ExpiresAt = now.ToUnixTimeSeconds() - 1 } };
        var expiredAssets = LocalItemRules.WithItems(fixture.Assets,
            LocalItemRules.All(fixture.Assets).Select(item => item.InstanceId == expiredTrace.InstanceId ? expiredTrace : item));
        Check.Throws<InvalidDataException>(() => LocalValorTraceTrade.PlanGold(fixture.Account, expiredAssets,
            new(new LocalSellCommand(61, 1, 2, [new(0, expiredTrace.Slot, 1)]), now, null), ready));

        // 严禁在普通 NPC 商店以普通出售卖出勇者光迹（防止 0 金吞材料）
        var ordinaryReject = await executor.ExecuteAsync(new LocalSellCommand(62, 2, 15, [new(0, source.Slot, 1)]), fixture.Context(), default);
        Check.Equal(LocalCommerceStatus.Rejected, ((LocalCommerceOutcome)ordinaryReject.Outcome!).Result);

        var wire = Client110CommercePackets.ValorTraceCounts(1,4,5);
        Check.True(wire.SequenceEqual(new byte[]{1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,5,0,4,0}));
        var goldCap = sold.Assets with {CashPurchases=sold.Assets.CashPurchases.SetItem(
            LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.GoldQuotaProduct),new(
                LocalCashPurchaseLimits.WeekStart(now,DayOfWeek.Thursday),59))};
        Check.Throws<InvalidDataException>(()=>LocalValorTraceTrade.PlanGold(sold.Account,goldCap,new(sale,now,null),ready));
        var thursdayReset = new DateTimeOffset(2026,12,3,6,0,0,TimeSpan.FromHours(8));
        long priorThursday = thursdayReset.AddDays(-7).ToUnixTimeSeconds();
        var week = sold.Assets with { CashPurchases = sold.Assets.CashPurchases
            .SetItem(LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.GoldQuotaProduct),new(priorThursday,59))
            .SetItem(LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.MedalQuotaProduct),new(priorThursday,179))
            .SetItem(LocalNpcPurchaseRules.Counter(13),new(priorThursday,2)) };
        var monday = thursdayReset.AddDays(-3);
        Check.Equal(new LocalValorTraceCounts(1,59,179),ready.ValorTraceTrade.Counts(week,monday));
        Check.Equal(new LocalValorTraceCounts(1,59,179),ready.ValorTraceTrade.Counts(week,thursdayReset.AddSeconds(-1)));
        Check.Equal(new LocalValorTraceCounts(1,0,0),ready.ValorTraceTrade.Counts(week,thursdayReset));
        var shopLimit = ready.ResolveNpc(sold.Account.Selected!,1,2,13).Purchase!.Limit!;
        Check.Equal(2u,LocalNpcPurchaseRules.Window(sold.Account.Selected!,week,13,shopLimit,monday).Used);
        Check.Equal(0u,LocalNpcPurchaseRules.Window(sold.Account.Selected!,week,13,shopLimit,thursdayReset).Used);
    }

    private static Task ValorTraceByEventPhaseVariants()
    {
        const uint preClearNpc = 100001567;
        const uint postClearNpc = 100001949;
        const string material = "[stackable type]\n`[material]` 1\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
        _ = CommerceTests.FixtureCatalog(prepare:false, change:(texts,indices) =>
        {
            var towns = (Dictionary<long,string>)indices["town"];
            var npcs = (Dictionary<long,string>)indices["npc"];
            var stackables = (Dictionary<long,string>)indices["stackable"];
            towns[152] = "town/bakal_raid.twn";
            texts["town/bakal_raid.twn"] = """
                [phase shift]
                [condition]
                `[by event]` 0
                [phase Index]
                0
                [/phase shift]
                [phase shift]
                [condition]
                `[by event]` 1
                [phase Index]
                1
                [/phase shift]
                [area]
                1 `waitroom.map`
                [phase]
                `waitroom.map`
                `waitroom_clear.map`
                [/phase]
                [permission]
                [need level]
                110
                [/permission]
                [/area]
                [area]
                2 `camp1.map`
                [phase]
                `camp1.map`
                `camp1_clear.map`
                [/phase]
                [permission]
                [need level]
                110
                [/permission]
                [/area]
                """;
            texts["map/waitroom.map"] = $"[NPC]\n{preClearNpc} `[left]` 100 100 0\n[/NPC]\n";
            texts["map/waitroom_clear.map"] = $"[NPC]\n{postClearNpc} `[left]` 100 100 0\n[/NPC]\n";
            texts["map/camp1.map"] = "[NPC]\n[/NPC]\n";
            texts["map/camp1_clear.map"] = $"[NPC]\n{postClearNpc} `[left]` 100 100 0\n[/NPC]\n";
            npcs[preClearNpc] = "npc/bakal_pre.npc";
            npcs[postClearNpc] = "npc/bakal_post.npc";
            texts["npc/bakal_pre.npc"] = "[role]\n`[item shop]` 2 `[limit trading system]` 0\n[/role]\n";
            texts["npc/bakal_post.npc"] = "[role]\n`[item shop]` 2 `[limit trading system]` 0\n[/role]\n";
            texts["itemshop/local.shp"] = $"[NPC]\n{preClearNpc}\n[type]\n`[etc shop]`\n[sell info]\n[item list]\n13\n[/item list]\n[/sell info]\n";
            texts["stackable/local.stk"] = material + "[weekly delete item]\n4\n";
            texts["stackable/medal.stk"] = material + "[need material]\n10 1\n[/need material]\n";
            texts["stackable/goods.stk"] = material + "[need material]\n12 2\n[/need material]\n[purchase limit]\n`account` `weekly` 2\n[/purchase limit]\n";
            stackables[12] = "stackable/medal.stk";
            stackables[13] = "stackable/goods.stk";
            texts["etc/limittradingsystem.cos"] = $"""
                [limit trading system]
                    [trader]
                        [no] 1
                        [npc index list] {preClearNpc} {postClearNpc}
                        [tradable item list]
                            [item]
                                [trade item] 10
                                [trade target item] 12
                                [selling price] 75000
                                [shop index] 2
                                [icon img index] 44
                            [/item]
                        [/tradable item list]
                        [weekly character tradable count] -1
                        [weekly total item tradable count] 180
                        [weekly total gold tradable count] 60
                    [/trader]
                [/limit trading system]
                """;
            var client110 = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
            client110.Prepare();
            var lobby = new LocalCharacter(1,0,"bakal",0,110,0,1,new(ImmutableDictionary<string,long>.Empty),152,1,0,0,0,0,"");
            var camp = lobby with { Area = 2 };
            Check.Equal(12u, client110.ResolveNpc(lobby, preClearNpc, uint.MaxValue, 12).TemplateId);
            Check.Equal(12u, client110.ResolveNpc(lobby, postClearNpc, uint.MaxValue, 12).TemplateId);
            Check.Equal(13u, client110.ResolveNpc(lobby, preClearNpc, 2, 13).TemplateId);
            client110.RequireNpc(lobby, preClearNpc);
            client110.RequireNpc(lobby, postClearNpc);
            Check.Equal(12u, client110.ResolveNpc(camp, postClearNpc, uint.MaxValue, 12).TemplateId);
            client110.RequireNpc(camp, postClearNpc);
            Check.Throws<InvalidDataException>(() => client110.ResolveNpc(camp, preClearNpc, uint.MaxValue, 12));
            Check.Throws<InvalidDataException>(() => client110.RequireNpc(camp, preClearNpc));

            // 100 级契约保持保守交集：互斥 [by event] 变体仍拒绝。
            var client100 = LocalCommerceCatalog.Parse(texts, indices);
            client100.Prepare();
            Check.Throws<InvalidDataException>(() => client100.RequireNpc(lobby, preClearNpc));
            Check.Throws<InvalidDataException>(() => client100.RequireNpc(camp, postClearNpc));
        });
        return Task.CompletedTask;
    }
}
