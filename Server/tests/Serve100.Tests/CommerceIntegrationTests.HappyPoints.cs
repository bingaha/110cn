using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class HappyShop:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)
            =>new(commodity,10,1,commodity==1?60u:30u){CeraOnly=commodity==2};
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
    }

    internal static Task HappyPointsCheckout()
    {
        var (account,before)=GiftState();
        var reward=new LocalGiftBoxReward(2681917,100000,null){Wallet=new(HappyPoints:100000)};
        var box=RandomGift(new LocalGiftBoxRandomPool(1,[new(100000,reward)]));
        var plan=LocalGiftBoxRules.Plan(account,before,65,[],box,GiftNow,random:_=>0);
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
        Check.True(plan.Assets.Items.IsEmpty);
        Check.Equal(100000L,plan.Assets.HappyPoints);
        Check.Equal(50L,plan.Assets.Cera);
        Check.Equal("013200000000000000A0860100",Convert.ToHexString(LocalEntryPackets.AccountWallet(50,100000)));
        LocalAssetsSnapshot Buy(long points,params uint[] ids)
        {
            var assets=before with {Items=[],HappyPoints=points};
            var buyer=account with {HappyPoints=points};
            var purchase=LocalCashCartRules.Plan(buyer,assets,
                [..ids.Select(id=>new LocalCashBuySelection(id,0,255,255))],GiftNow,new HappyShop(),new Items(),null);
            LocalAssetsRules.ValidateGameplayPlan(buyer,assets,purchase.Character,purchase.Assets);
            return purchase.Assets;
        }
        var funded=account with {HappyPoints=2000};
        var wallet=before with {HappyPoints=2000};
        var expansion=CashAvatarCapacityTests.Offers[0];
        var expanded=LocalCashAvatarCapacityRules.PlanPurchase(funded,wallet,expansion);
        LocalCashAvatarCapacityRules.ValidateTransition(funded,wallet,expanded.Character,expanded.Assets);
        Check.Equal(20L,expanded.Assets.HappyPoints);
        Check.Equal(50L,expanded.Assets.Cera);
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarCapacityRules.PlanPurchase(funded,wallet,expansion with {CeraOnly=true}));
        var mixed=Buy(100000,2,1);
        Check.Equal(99940L,mixed.HappyPoints);
        Check.Equal(20L,mixed.Cera);
        var partial=Buy(45,1,2);
        Check.Equal(0L,partial.HappyPoints);
        Check.Equal(5L,partial.Cera);
        Check.Equal(50L,Buy(100000,1).Cera);
        Check.Throws<InvalidDataException>(()=>Buy(39,1,2));
        Check.Throws<InvalidDataException>(()=>Buy(100000,2,2));
        return Task.CompletedTask;
    }
}
