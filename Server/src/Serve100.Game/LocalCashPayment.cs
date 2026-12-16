namespace Serve100.Game;

public sealed partial record LocalAccountSnapshot
{
    public long HappyPoints {get;init;}
}

public static class LocalHappyPoints
{
    public const uint TemplateId=2681917;

    public static bool Paid(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
        =>next.Cera<=before.Cera && next.HappyPoints<=before.HappyPoints
            && (next.Cera<before.Cera || next.HappyPoints<before.HappyPoints);

    public static LocalWalletChange Payment(LocalAssetsSnapshot before,long total,long eligible)
    {
        if(total<0 || eligible<0 || eligible>total || before.HappyPoints is <0 or >int.MaxValue)
            throw new InvalidDataException("Invalid purchase payment");
        long points=Math.Min(before.HappyPoints,eligible);
        return new(Cera:points-total,HappyPoints:-points);
    }

    public static LocalWalletChange Payment(LocalAssetsSnapshot before,LocalCashOffer offer)
        =>Payment(before,offer.Cera,offer.CeraOnly?0:offer.Cera);
}

public static class LocalCashPaymentRules
{
    public static void RequireOffer(LocalCashOffer offer)
    {
        if(offer.MileageOnly&&(offer.Cera!=0||offer.Gold!=0||offer.MileagePrice>int.MaxValue||offer.NativeFreePointOnly
            ||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0||offer.TargetAccountCargoCapacity!=0||offer.TargetAvatarExpansion!=0
            ||offer.NameTag is not null||offer.RevivalCoins||offer.PetTemplate is not null||offer.Premium is not null||offer.CharacterSlot is not null
            ||offer.SkillStyle is not null||offer.BattlePass is not null||offer.FestivalBonus is not null
            ||offer.OriginalCommodity!=0||offer.RequiredCouponTemplates.IsDefault||!offer.RequiredCouponTemplates.IsEmpty
            ||offer.BonusItems.IsDefault||!offer.BonusItems.IsEmpty||offer.CharacterRestriction!=0||offer.CharacterDailyLimit!=0))
            throw new InvalidDataException("Mileage cash page requires its complete ordinary quote and independent wallet");
        if(!offer.MileageOnly&&offer.MileagePrice!=0)throw new InvalidDataException("Ordinary cash offer contains an unqualified mileage charge");
        // Native point-only checkout accumulates the actual resource price,
        // including zero. Only a separately verified free weekly source can
        // enter this path; unknown zero-price rows remain unavailable.
        if(offer.NativeFreePointOnly&&(offer.Cera!=0||offer.Gold!=0
            ||offer.AccountRestriction is 0 or >int.MaxValue||offer.AccountLimit is 0 or >byte.MaxValue
            ||offer.AccountPeriod!=LocalCashPurchasePeriod.Weekly||offer.CharacterRestriction!=0||offer.CharacterDailyLimit!=0
            ||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0||offer.TargetAccountCargoCapacity!=0
            ||offer.TargetAvatarExpansion!=0||offer.NameTag is not null||offer.RevivalCoins||offer.PetTemplate is not null
            ||offer.BonusItems.IsDefault||!offer.BonusItems.IsEmpty||offer.OriginalCommodity!=0
            ||offer.RequiredCouponTemplates.IsDefault||!offer.RequiredCouponTemplates.IsEmpty
            ||offer.OwnedItemExclusions.IsDefault||!offer.OwnedItemExclusions.IsEmpty))
            throw new InvalidDataException("Free point-only cash product requires its verified weekly acquisition policy");
        if(offer.Gold!=0&&(offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0
            ||offer.TargetAccountCargoCapacity!=0||offer.TargetAvatarExpansion!=0||offer.NameTag is not null
            ||offer.RevivalCoins||offer.PetTemplate is not null||offer.AccountRestriction!=0||offer.CharacterRestriction!=0
            ||offer.AccountLimit!=0||offer.CharacterDailyLimit!=0||offer.OwnedItemExclusions.IsDefault||!offer.OwnedItemExclusions.IsEmpty
            ||offer.BonusItems.IsDefault||!offer.BonusItems.IsEmpty||offer.OriginalCommodity!=0
            ||offer.RequiredCouponTemplates.IsDefault||!offer.RequiredCouponTemplates.IsEmpty))
            throw new InvalidDataException("Gold cash product requires its verified ordinary acquisition policy");
    }
}
