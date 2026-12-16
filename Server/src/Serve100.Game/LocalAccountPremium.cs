using System.Collections.Immutable;

namespace Serve100.Game;

// Account-owned services. Timed services persist deadlines; native packets carry remaining seconds.
public sealed record LocalAccountPremium(long ConquerorExpiresAt=0,long SkillMasterExpiresAt=0)
{
    public byte CharacterSlotExpansion {get;init;}
    public long CrystalExpiresAt {get;init;}
    // 84 = 成长契约（经验加成）。90 版 premium.go 注释：22 霸王/27 达人/84 成长/97 晶。
    public long GrowthExpiresAt {get;init;}
    // 56 (0x38) = 110CN 黑钻会员（HUD 图标、越战越勇黑钻档、188 疲劳、通关 +10% 经验、下排免费黑钻翻牌及联动 N487 VIP3）。
    public long BlackDiamondExpiresAt {get;init;}
    public LocalServiceDeadlines Services {get;init;}=LocalServiceDeadlines.Empty;
    public LocalBattlePassState BattlePass {get;init;}=LocalBattlePassState.Empty;
    public static LocalAccountPremium Empty { get; }=new();
}
public sealed record LocalPremiumPurchase(ImmutableArray<LocalCashBuySelection> Lines,DateTimeOffset PurchasedAt)
{public ImmutableArray<uint> QualitySeeds { get; init; }=[];}

public static class LocalPremiumRules
{
    public const byte Conqueror=22;
    public const byte SkillMaster=27;
    public const byte BlackDiamond=56;
    public const byte Crystal=97;
    public const byte Growth=84;
    public const byte BlackDiamondVipTier=3;
    public const ushort BaseFatigueLimit=156;
    public const ushort BlackDiamondFatigueBonus=32;
    public const ushort BlackDiamondFatigueLimit=BaseFatigueLimit+BlackDiamondFatigueBonus;
    public const int BlackDiamondClearExpBonusPercent=10;
    public const uint CrystalCommodity=103061,CrystalTemplateId=10000389,CrystalGold=1_500_000;
    public const string CrystalSourceHash="EB9766C0B0AFFFC814BCD2AC94FEE56E3B2C7DC3F09859F764C6867356437DDF";
    public const uint SkillMasterCommodity=105771,SkillMasterTemplateId=490706834,SkillMasterGold=4_000_000;
    public const string SkillMasterSourceHash="E2D83C4E3C2B5A16F33205074F8B3DB9B5A23F7630407F59889BCE4A8DA0C071";
    public const uint Commodity=105770,TemplateId=490706833,Duration=7*86400,Gold=2_000_000;
    public const string SourceHash="521E033C0762AA35A47977526DCF4C9AD3B113D138E42AB4F273543D98AE4EA5";
    public static void Validate(LocalAccountPremium state)
    {
        if(state is null||state.ConquerorExpiresAt<0||state.ConquerorExpiresAt>DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ||state.SkillMasterExpiresAt<0||state.SkillMasterExpiresAt>DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ||state.CrystalExpiresAt<0||state.CrystalExpiresAt>DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ||state.GrowthExpiresAt<0||state.GrowthExpiresAt>DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ||state.BlackDiamondExpiresAt<0||state.BlackDiamondExpiresAt>DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            throw new InvalidDataException("Account premium deadline is invalid");
        _=LocalCharacterSlots.Capacity(state);
        LocalCharacterServiceRules.Validate(state.Services,LocalServiceUsage.Empty);
        LocalBattlePassRules.Validate(state.BattlePass);
    }
    public static bool IsBlackDiamondActive(LocalAccountPremium state,DateTimeOffset now)
        =>Remaining(state,BlackDiamond,now)>0;
    public static ushort EffectiveFatigueLimit(LocalAccountPremium state,DateTimeOffset now)
        =>IsBlackDiamondActive(state,now)?BlackDiamondFatigueLimit:BaseFatigueLimit;
    public static ulong Remaining(LocalAccountPremium state,DateTimeOffset now)
        =>Remaining(state,Conqueror,now);
    public static ulong Remaining(LocalAccountPremium state,byte type,DateTimeOffset now)
    {Validate(state);return checked((ulong)Math.Max(0,Deadline(state,type)-now.ToUnixTimeSeconds()));}
    public static long Deadline(LocalAccountPremium state,byte type)=>type switch
    {Conqueror=>state.ConquerorExpiresAt,SkillMaster=>state.SkillMasterExpiresAt,BlackDiamond=>state.BlackDiamondExpiresAt,Crystal=>state.CrystalExpiresAt,Growth=>state.GrowthExpiresAt,LocalCharacterServiceRules.AutoRepairPurchaseType=>state.Services.Get(6),LocalFastJarService.PurchaseType=>state.Services.Get(LocalFastJarService.Slot),LocalSevenBuffService.PurchaseType=>state.Services.Get(LocalSevenBuffService.Slot),LocalHpMpRecoveryService.PurchaseType=>state.Services.Get(4),LocalDoubleJarService.PurchaseType=>state.Services.Get(LocalDoubleJarService.Slot),LocalQuestHelperService.PurchaseType=>state.Services.Get(LocalQuestHelperService.Slot),LocalFreeStaminaService.PurchaseType=>state.Services.Get(LocalFreeStaminaService.Slot),_=>throw new InvalidDataException("Unsupported premium type")};
    public static bool AllowsLevel(LocalAccountSnapshot account,byte minimum,bool eligible,DateTimeOffset now,bool allowPremium=true)
        =>account.Selected is {} character && (character.Level>=minimum
            ||eligible&&allowPremium&&Remaining(account.Premium,now)>0&&(int)character.Level+10>=minimum);
    // Pinned PVF [overequip list]: normal weapon/armor/accessory/special equipment; no flag, pet or artifact.
    public static bool Eligible(LocalItemTemplate template)=>template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
        &&template.WornSlot is >=12 and <=23 or 25;
    public static void RequireOffer(LocalCashOffer offer)
    {
        bool characterService=offer.Premium?.Type is LocalCharacterServiceRules.AutoRepairPurchaseType or LocalFastJarService.PurchaseType or LocalSevenBuffService.PurchaseType or LocalHpMpRecoveryService.PurchaseType or LocalDoubleJarService.PurchaseType or LocalQuestHelperService.PurchaseType or LocalFreeStaminaService.PurchaseType;
        bool known=offer.Commodity==Commodity&&offer.TemplateId==TemplateId&&offer.Gold==Gold
                &&offer.Premium==new LocalPremiumOffer(Conqueror,Duration,SourceHash)
            ||offer.Commodity==SkillMasterCommodity&&offer.TemplateId==SkillMasterTemplateId&&offer.Gold==SkillMasterGold
                &&offer.Premium==new LocalPremiumOffer(SkillMaster,Duration,SkillMasterSourceHash)
            ||offer.Commodity==CrystalCommodity&&offer.TemplateId==CrystalTemplateId&&offer.Gold==CrystalGold
                &&offer.Premium==new LocalPremiumOffer(Crystal,Duration,CrystalSourceHash)
            ||offer.Commodity==LocalCharacterServiceRules.AutoRepairCommodity&&offer.TemplateId==LocalCharacterServiceRules.AutoRepairTemplate
                &&offer.Gold==0&&offer.Cera==LocalCharacterServiceRules.AutoRepairPrice
                &&offer.Premium==new LocalPremiumOffer(LocalCharacterServiceRules.AutoRepairPurchaseType,Duration,LocalCharacterServiceRules.AutoRepairHash)
            ||LocalFastJarService.Matches(offer)||LocalSevenBuffService.Matches(offer)||LocalHpMpRecoveryService.Matches(offer)
            ||LocalDoubleJarService.Matches(offer)||LocalQuestHelperService.Matches(offer)||LocalFreeStaminaService.Matches(offer);
        if(!known||offer.Count!=1||offer.Cera!=0&&!characterService||offer.NativeFreePointOnly
            ||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0||offer.TargetAccountCargoCapacity!=0
            ||offer.TargetAvatarExpansion!=0||offer.NameTag is not null||offer.PetTemplate is not null||offer.RevivalCoins||offer.BattlePass is not null
            ||offer.AccountRestriction!=0||offer.CharacterRestriction!=0||offer.AccountLimit!=0||offer.CharacterDailyLimit!=0
            ||offer.OriginalCommodity!=0||offer.BonusItems.IsDefaultOrEmpty==false||offer.BonusItems.IsDefault
            ||offer.RequiredCouponTemplates.IsDefault||!offer.RequiredCouponTemplates.IsEmpty
            ||offer.OwnedItemExclusions.IsDefault||!offer.OwnedItemExclusions.IsEmpty)
            throw new InvalidDataException("Premium purchase does not match the verified current SKU and complete service");
    }
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog)
    {
        LocalAssetsRules.Validate(before,account);
        var quote=Quote(account,before,purchase,catalog,null);
        if(purchase.Lines.Any(line=>!line.Ordinary||catalog.ResolveCash(account.Selected!,line.Commodity) is {Premium:null,CharacterSlot:null}))
            throw new InvalidDataException("Mixed premium carts require the complete commerce item plan");
        return before with {Gold=before.Gold-quote.Gold,Cera=before.Cera-quote.Cera,HappyPoints=before.HappyPoints-quote.Points,Premium=quote.Premium,LastMove=null};
    }
    /// <summary>
    /// 契约道具开启：按天数累加到账号到期时间。
    /// 与 Extend 的区别是不校验商品来源哈希——礼包开出的契约道具天数与商城档位不同。
    /// </summary>
    public static LocalAccountPremium Grant(LocalAccountPremium before,byte type,int seconds,DateTimeOffset now)
    {
        Validate(before);
        if(seconds<=0||now.ToUnixTimeSeconds()<=0)throw new InvalidDataException("Contract grant duration is invalid");
        long deadline=checked(Math.Max(now.ToUnixTimeSeconds(),Deadline(before,type))+seconds);
        var premium=type switch
        {
            Conqueror=>before with {ConquerorExpiresAt=deadline},
            SkillMaster=>before with {SkillMasterExpiresAt=deadline},
            BlackDiamond=>before with {BlackDiamondExpiresAt=deadline},
            Crystal=>before with {CrystalExpiresAt=deadline},
            Growth=>before with {GrowthExpiresAt=deadline},
            _=>throw new InvalidDataException("Unsupported contract premium type")
        };
        Validate(premium);return premium;
    }
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {        Validate(before);
        if(offer.Type==LocalCharacterServiceRules.AutoRepairPurchaseType)return LocalCharacterServiceRules.Extend(before,offer,now);
        if(offer.Type==LocalFastJarService.PurchaseType)return LocalFastJarService.Extend(before,offer,now);
        if(offer.Type==LocalSevenBuffService.PurchaseType)return LocalSevenBuffService.Extend(before,offer,now);
        if(offer.Type==LocalHpMpRecoveryService.PurchaseType)return LocalHpMpRecoveryService.Extend(before,offer,now);
        if(offer.Type==LocalDoubleJarService.PurchaseType)return LocalDoubleJarService.Extend(before,offer,now);
        if(offer.Type==LocalQuestHelperService.PurchaseType)return LocalQuestHelperService.Extend(before,offer,now);
        if(offer.Type==LocalFreeStaminaService.PurchaseType)return LocalFreeStaminaService.Extend(before,offer,now);
        string? hash=offer.Type switch {Conqueror=>SourceHash,SkillMaster=>SkillMasterSourceHash,Crystal=>CrystalSourceHash,_=>null};
        if(hash is null||offer.Seconds!=Duration||offer.ResourceHash!=hash||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Unsupported premium duration or source");
        // Explicit 90CN reference server policy; not claimed as a recovered 100 client formula.
        long deadline=checked(Math.Max(now.ToUnixTimeSeconds(),Deadline(before,offer.Type))+offer.Seconds);
        var premium=offer.Type switch
        {
            Conqueror=>before with {ConquerorExpiresAt=deadline},
            SkillMaster=>before with {SkillMasterExpiresAt=deadline},
            Crystal=>before with {CrystalExpiresAt=deadline},
            _=>throw new InvalidDataException("Unsupported premium type")
        };
        Validate(premium);return premium;
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,ILocalCashAvatarCatalog? avatars=null,ILocalItemTemplates? templates=null)
    {
        var quote=Quote(account,before,purchase,catalog,avatars);
        var plan=LocalCashCartRules.Plan(account,before,purchase.Lines,purchase.PurchasedAt,catalog,
            templates??EmptyTemplates.Instance,avatars,purchase.QualitySeeds);
        var expectedPremium=plan.ContractGrant is null ? quote.Premium : plan.Assets.Premium;
        if(character.Id!=account.Selected!.Id||next.Premium!=expectedPremium||next.Gold!=before.Gold-quote.Gold
            ||next.HappyPoints!=before.HappyPoints-quote.Points||next.Cera!=before.Cera-quote.Cera||next.Coin!=before.Coin+quote.Coins)
            throw new InvalidDataException("Premium cart must commit all quoted payments and the exact account deadline together");
        if(!LocalItemRules.SameAssets(plan.Assets,next)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=plan.Character},account with {Selected=character}))
            throw new InvalidDataException("Premium cart must commit exactly its full grants source debits counters and buyer state");
    }
    private sealed class EmptyTemplates:ILocalItemTemplates
    {internal static EmptyTemplates Instance { get; }=new();public LocalItemTemplate? Get(uint id)=>null;}
    private static (LocalAccountPremium Premium,long Gold,long Cera,long Coins,long Points) Quote(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,ILocalCashAvatarCatalog? avatars)
    {
        LocalAssetsRules.Validate(before,account);
        if(purchase.Lines.IsDefaultOrEmpty||purchase.Lines.Length>255||purchase.PurchasedAt.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Premium cart or purchase time is invalid");
        var premium=before.Premium;long eligible=0,gold=0,cera=0,coins=0;bool changed=false;
        foreach(var line in purchase.Lines)
        {
            if(line is null)throw new InvalidDataException("Premium cart row is absent");
            if(!line.Ordinary)
            {
                if(line.CouponTemplate!=0||line.CouponSlot!=0)throw new InvalidDataException("Avatar coupon is unsupported");
                var avatar=(avatars??throw new InvalidDataException("Premium mixed avatar quote is unavailable"))
                    .Resolve(account.Selected!,line.Commodity,line.AvatarFlag,line.AbilityId,line.PurchaseModel);
                LocalCashAvatarRules.RequireOffer(avatar);
                if(avatar.Commodity!=line.Commodity||avatar.AvatarFlag!=line.AvatarFlag||avatar.AbilityId!=line.AbilityId||avatar.PurchaseModel!=line.PurchaseModel)
                    throw new InvalidDataException("Premium mixed avatar quote identity changed");
                cera=checked(cera+avatar.Cera);
                if(!catalog.RequiresCera(avatar.Template.TemplateId))eligible=checked(eligible+avatar.Cera);
                if(avatar.Cera>0&&catalog.PurchaseMileage(avatar.Commodity,avatar.Cera)>0)changed=true;
                continue;
            }
            var offer=catalog.ResolveCash(account.Selected!,line.Commodity);LocalCashPaymentRules.RequireOffer(offer);
            if(offer.MileageOnly||catalog.PurchaseMileage(offer.Commodity,offer.Cera)>0)changed=true;
            if(offer.FestivalBonus is not null){LocalFestivalPurchaseBonusRules.RequireOffer(offer);changed=true;}
            if(offer.Commodity!=line.Commodity||offer.Count==0||!offer.MileageOnly&&!offer.NativeFreePointOnly&&(offer.Cera==0&&offer.Gold==0||offer.Cera!=0&&offer.Gold!=0))
                throw new InvalidDataException("Premium cart quote identity or payment changed");
            gold=checked(gold+offer.Gold);cera=checked(cera+offer.Cera);
            if(!offer.CeraOnly)eligible=checked(eligible+offer.Cera);
            if(offer.RevivalCoins)coins=checked(coins+offer.Count);
            if(offer.CharacterSlot is not null)
            {
                if(line.CouponTemplate!=0||line.CouponSlot!=0)throw new InvalidDataException("Character slot coupon payment is unsupported");
                premium=LocalCharacterSlots.Buy(premium,offer);changed=true;continue;
            }
            if(offer.BattlePass is not null)
            {
                if(line.CouponTemplate!=0||line.CouponSlot!=0)throw new InvalidDataException("Battle Pass coupon is unsupported");
                premium=LocalBattlePassRules.Buy(premium,offer);changed=true;continue;
            }
            if(offer.Premium is null)continue;
            if(line.CouponTemplate!=0||line.CouponSlot!=0)throw new InvalidDataException("Premium coupon is unsupported");
            RequireOffer(offer);premium=Extend(premium,offer.Premium,purchase.PurchasedAt);changed=true;
        }
        var payment=LocalHappyPoints.Payment(before,cera,eligible);
        if(!changed||before.Gold<gold||before.Cera < -payment.Cera)throw new InvalidDataException("Premium cart lacks an entitlement or complete payment");
        return(premium,gold,-payment.Cera,coins,-payment.HappyPoints);
    }
    public static void ValidateNewWear(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        var now=DateTimeOffset.UtcNow;var wearer=account with {Selected=character};
        var old=LocalItemRules.All(before);
        foreach(var row in LocalItemRules.All(next).Where(r=>r.Location==3))
            if(!old.Any(r=>r.InstanceId==row.InstanceId&&r.Location==3&&r.Slot==row.Slot)
                &&!AllowsLevel(wearer,row.Template.MinimumLevel,Eligible(row.Template),now))
                throw new InvalidDataException("New equipment wear requires the current level or active account contract");
        foreach(var row in character.Gameplay.SpecialAssets.Items.Where(r=>r.Location==3))
            if(!account.Selected!.Gameplay.SpecialAssets.Items.Any(r=>r.InstanceId==row.InstanceId&&r.Location==3&&r.Slot==row.Slot)
                &&!AllowsLevel(wearer,row.Template.MinimumLevel,row.Template.Kind==LocalSpecialItemKind.Avatar,now))
                throw new InvalidDataException("New special wear requires the current level or active avatar contract");
    }
}
