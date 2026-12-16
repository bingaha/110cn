namespace Serve100.Game;

/// <summary>The three matched cash services change the existing character inventory in its shared transaction.</summary>
public static class LocalInventoryExpansionRules
{
    public static ushort Target(uint commodity,uint template)=> (commodity,template) switch
    {
        (101098,2660296)=>8,
        (102046,2660297)=>16,
        (102531,2683675)=>24,
        _=>0
    };

    public static LocalAssetsSnapshot PlanPurchase(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCashOffer offer)
    {
        LocalAssetsRules.Validate(before,account);
        ushort target=Target(offer.Commodity,offer.TemplateId);
        if(target==0 || offer.TargetBagExpansion!=target || offer.Count!=1 || offer.Cera==0
            || before.BagExpansion+8!=target || offer.TargetAvatarExpansion!=0 || offer.TargetPersonalCargoCapacity!=0 || offer.TargetExtendedPersonalCargoCapacity!=0
            || offer.TargetAccountCargoCapacity!=0 || offer.NameTag is not null)
            throw new InvalidDataException("Inventory expansion requires the next matched character stage");
        if(before.Cera < -LocalHappyPoints.Payment(before,offer).Cera)throw new InvalidDataException("Insufficient CERA");
        // No transient coupon or new identity is manufactured for a cash service.
        return LocalAssetMutations.PlanChange(account,before,[],[],LocalHappyPoints.Payment(before,offer)) with {BagExpansion=target};
    }
}
