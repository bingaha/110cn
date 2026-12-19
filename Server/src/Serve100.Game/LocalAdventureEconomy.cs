using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalAdventureState
{
    public int Level {get;init;}=1;
    public ulong LevelExperience {get;init;}
    public ulong CapsuleCharge {get;init;}
    public uint Points0 {get;init;}
    public uint Points1 {get;init;}
    public uint Points2 {get;init;}
    public uint Points3 {get;init;}
    public uint Points4 {get;init;}
    public ulong ShopExperienceRemainder {get;init;}
    public int PurchaseMonth {get;init;}
    public ImmutableDictionary<uint,uint> Purchases {get;init;}=ImmutableDictionary<uint,uint>.Empty;

    public bool SameEconomy(LocalAdventureState other)=>Level==other.Level&&LevelExperience==other.LevelExperience
        &&CapsuleCharge==other.CapsuleCharge&&Points0==other.Points0&&Points1==other.Points1&&Points2==other.Points2
        &&Points3==other.Points3&&Points4==other.Points4&&ShopExperienceRemainder==other.ShopExperienceRemainder
        &&PurchaseMonth==other.PurchaseMonth&&(ReferenceEquals(Purchases,other.Purchases)
        ||Purchases.Count==other.Purchases.Count&&Purchases.All(p=>other.Purchases.TryGetValue(p.Key,out uint value)&&value==p.Value));
}

public sealed partial record LocalAccountSnapshot
{
    [JsonIgnore] public LocalAdventureEconomyCatalog? AdventureEconomy {get;init;}
}

public sealed record LocalAdventureOffer(byte Category,uint ItemId,int MinimumLevel,uint Price,uint MonthlyLimit);
public sealed record LocalAdventureShop(uint MaximumPoints,bool ResetPoints);
public readonly record struct LocalAdventureFourStats(int Strength,int Intelligence,int Vitality,int Spirit);
public sealed record LocalAdventureEconomyCatalog(int MaximumLevel,ImmutableDictionary<int,ulong> Thresholds,decimal MaxLevelExperienceRate,
    uint MinimumCharge,uint FullCharge,uint CapsuleCount,byte MinimumCharacterLevel,byte MaximumCharacterLevel,uint CapsuleExperience,
    uint ExchangeExperience,ImmutableDictionary<byte,LocalAdventureShop> Shops,ImmutableDictionary<(byte,uint),LocalAdventureOffer> Offers)
{
    public ImmutableHashSet<uint> AccountRubies {get;init;}=ImmutableHashSet<uint>.Empty;
    public ImmutableArray<LocalAdventureFourStats> FourStatsByLevel {get;init;}=[];
    public byte CharacterMaxLevel {get;init;}=LocalProgressionRules.MaximumLevel;
    // Each PVF row is the total at that level, including benefits retained from earlier levels.
    public LocalAdventureFourStats FourStatsAt(int level)=>level>=1&&level<=FourStatsByLevel.Length?FourStatsByLevel[level-1]:
        throw new InvalidDataException("Adventure level has no four-stat resource row");
    public ulong NextExperience(int level)=>level>=1&&level<=MaximumLevel&&Thresholds.TryGetValue(checked(level+1),out var value)&&value>0?value:
        throw new InvalidDataException("Adventure experience threshold is missing");
    public ulong ChargeConsumed(ulong charge)=>FullCharge==0?0ul:Math.Min(charge,FullCharge)/MinimumCharge*MinimumCharge;
    public uint CapsulePreview(ulong charge)=>FullCharge==0||CapsuleCount==0?0u:checked((uint)(ChargeConsumed(charge)/MinimumCharge*CapsuleExperience));
    public LocalAdventureState Earn(LocalAdventureState state,byte beforeLevel,ulong raw)
    {
        if(raw==0)return state;
        bool atCharacterCap=beforeLevel>=CharacterMaxLevel;
        ulong experience=atCharacterCap?checked((ulong)decimal.Truncate(raw*MaxLevelExperienceRate)):raw;
        ulong capacity=checked((ulong)FullCharge*CapsuleCount);
        bool capsule=FullCharge!=0&&CapsuleCount!=0;
        if(capsule&&state.CapsuleCharge>capacity||state.Level<1||state.Level>MaximumLevel||state.LevelExperience>=NextExperience(state.Level)
            ||state.Level==MaximumLevel&&state.LevelExperience!=0||state.Points0>Shops[0].MaximumPoints||state.ShopExperienceRemainder>=ExchangeExperience)
            throw new InvalidDataException("Invalid saved adventure progression");
        int level=state.Level;
        ulong total=checked(state.LevelExperience+experience);
        while(level<MaximumLevel&&total>=NextExperience(level)){total-=NextExperience(level);level++;}
        ulong points=checked(state.ShopExperienceRemainder+raw);
        return state with {Level=level,LevelExperience=level==MaximumLevel?0:total,
            CapsuleCharge=capsule?(atCharacterCap?state.CapsuleCharge+Math.Min(raw,capacity-state.CapsuleCharge):state.CapsuleCharge):0,
            ShopExperienceRemainder=points%ExchangeExperience,
            Points0=checked(state.Points0+(uint)Math.Min(points/ExchangeExperience,Shops[0].MaximumPoints-state.Points0))};
    }

    public LocalAdventureState ForMonth(LocalAdventureState state,DateTimeOffset now)
    {
        if(FullCharge==0||CapsuleCount==0)state=state with {CapsuleCharge=0};
        int month=checked((int)(LocalProgressionRules.DayKey(now)/100));
        if(state.PurchaseMonth>=month)return state;
        return state with {PurchaseMonth=month,Purchases=ImmutableDictionary<uint,uint>.Empty,
            Points1=Shops.TryGetValue(1,out var one)&&one.ResetPoints?0:state.Points1,
            Points2=Shops.TryGetValue(2,out var two)&&two.ResetPoints?0:state.Points2,
            Points3=Shops.TryGetValue(3,out var three)&&three.ResetPoints?0:state.Points3};
    }
}
