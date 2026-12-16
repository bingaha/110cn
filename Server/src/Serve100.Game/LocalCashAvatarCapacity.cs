using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCashAvatarCapacityStage(uint Commodity,uint TemplateId,ushort PreviousExpansion,ushort Expansion);
public sealed record LocalCashAvatarCapacityPlan(LocalCharacter Character,LocalAssetsSnapshot Assets);

/// <summary>Native avatar expansion is a cash service; extra slots are saved with this character's complete special assets.</summary>
public static class LocalCashAvatarCapacityRules
{
    public const ushort MaximumExpansion=520;
    // Native02BF7600 selects both commodity and display source from floor(extra/8), stages0..44 (100) / 0..64 (110CN).
    public static ImmutableArray<LocalCashAvatarCapacityStage> Stages {get;}=
    [
        new(102644,2683901,0,8),new(102645,2683902,8,16),new(102646,2683903,16,24),
        new(102647,2683904,24,32),new(102648,2683905,32,40),new(102649,2683906,40,48),
        new(102650,2683907,48,56),new(102651,2683908,56,64),new(102652,2683909,64,72),
        new(102653,2683910,72,80),new(102654,2683911,80,88),new(102655,2683912,88,96),
        new(102656,2683913,96,104),new(102657,2683914,104,112),new(102658,2683915,112,120),
        new(104415,490701718,120,128),new(104416,490701719,128,136),new(104417,490701720,136,144),
        new(104418,490701721,144,152),new(104419,490701722,152,160),new(104908,490702640,160,168),
        new(104909,490702641,168,176),new(104910,490702642,176,184),new(104911,490702643,184,192),
        new(104912,490702644,192,200),new(104913,490702645,200,208),new(104914,490702646,208,216),
        new(104915,490702647,216,224),new(104916,490702648,224,232),new(104917,490702649,232,240),
        new(104918,490702650,240,248),new(104919,490702651,248,256),new(104920,490702652,256,264),
        new(104921,490702653,264,272),new(104922,490702654,272,280),new(104923,490702655,280,288),
        new(104924,490702656,288,296),new(104925,490702657,296,304),new(104926,490702658,304,312),
        new(104927,490702659,312,320),new(104928,490702660,320,328),new(104929,490702661,328,336),
        new(104930,490702662,336,344),new(104931,490702663,344,352),new(104932,490702664,352,360),
        new(106473,490712533,360,368),new(106474,490712534,368,376),new(106475,490712535,376,384),
        new(106476,490712536,384,392),new(106477,490712537,392,400),new(106478,490712538,400,408),
        new(106479,490712539,408,416),new(106480,490712540,416,424),new(106481,490712541,424,432),
        new(106482,490712542,432,440),new(106513,490713177,440,448),new(106514,490713178,448,456),
        new(106515,490713179,456,464),new(106516,490713180,464,472),new(106517,490713181,472,480),
        new(106518,490713182,480,488),new(106519,490713183,488,496),new(106520,490713184,496,504),
        new(106521,490713185,504,512),new(106522,490713186,512,520)
    ];

    public static ushort Target(uint commodity,uint template)
        =>Stages.FirstOrDefault(stage=>stage.Commodity==commodity && stage.TemplateId==template)?.Expansion??0;

    public static LocalCashAvatarCapacityPlan PlanPurchase(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCashOffer offer)
    {
        LocalAssetsRules.Validate(before,account);var character=account.Selected!;
        LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
        var stage=Stages.FirstOrDefault(row=>row.Commodity==offer.Commodity && row.TemplateId==offer.TemplateId);
        if(stage is null || offer.TargetAvatarExpansion!=stage.Expansion || character.Gameplay.SpecialAssets.AvatarExpansion!=stage.PreviousExpansion
            || offer.Count!=1 || offer.Cera is 0 or >int.MaxValue || offer.TargetBagExpansion!=0 || offer.TargetPersonalCargoCapacity!=0 || offer.TargetExtendedPersonalCargoCapacity!=0
            || offer.TargetAccountCargoCapacity!=0 || offer.NameTag is not null || offer.RevivalCoins || offer.PetTemplate is not null
            || offer.BonusItems.IsDefault || !offer.BonusItems.IsEmpty || offer.AccountRestriction!=0 || offer.AccountLimit!=0
            || offer.CharacterRestriction!=0 || offer.CharacterDailyLimit!=0)
            throw new InvalidDataException("Avatar capacity purchase requires its next matched native stage and complete cash offer");
        if(before.Cera < -LocalHappyPoints.Payment(before,offer).Cera)throw new InvalidDataException("Insufficient CERA");
        var changed=character with {Gameplay=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with {AvatarExpansion=stage.Expansion}}};
        var assets=LocalAssetMutations.PlanChange(account,before,[],[],LocalHappyPoints.Payment(before,offer),nextCharacter:changed);
        return new(changed,assets);
    }

    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        var previous=account.Selected!;ushort oldExpansion=previous.Gameplay.SpecialAssets.AvatarExpansion,newExpansion=character.Gameplay.SpecialAssets.AvatarExpansion;
        if(oldExpansion==newExpansion)return;
        var restored=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with {AvatarExpansion=oldExpansion}};
        if(!Stages.Any(stage=>stage.PreviousExpansion==oldExpansion && stage.Expansion==newExpansion) || !LocalHappyPoints.Paid(before,next)
            || !LocalItemRules.SameAssets(before,next with {HappyPoints=before.HappyPoints,Cera=before.Cera})
            || character.Level!=previous.Level || character.State!=previous.State
            || !character.Stats.Values.OrderBy(pair=>pair.Key).SequenceEqual(previous.Stats.Values.OrderBy(pair=>pair.Key))
            || !LocalItemRules.SameProfile(restored,previous.Gameplay))
            throw new InvalidDataException("Avatar expansion must purchase exactly its next stage without changing unrelated facts");
    }
}
