using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>PVF free-card settlement owner. Gold and the default clear-reward
/// probability, item-type weights, rarity and grade-window fields are frozen from the clear-reward
/// resource. The conventional equipment index is reused without adding rows.</summary>
public sealed partial class LocalDungeonCardRewardCatalog : ILocalDungeonCardRewardCatalog
{
    public const string Policy="LocalInheritedGold/v1";
    public const string NativePolicy="PVFFreeCard/v2";
    // New plans bind the staged reference gold rule; persisted receipts keep
    // their original result and are never recalculated by this catalog.
    private const string Rules="solo-clear-gold-reference/v2;base=trunc(amount*175/1000);half=trunc(base*weighted-kills/2);group=trunc(float32(half)*weight);piece=trunc(float32(group)/2*weight);weight=solo-party*difficulty*(1+pvf-rank-bonus);variance-inclusive-integer-percent;no-blank-bonus;sha256-run-seed-level-weight-rule;reject-zero-overflow";
    private const string CommonPath="etc/itemdropinfo_common.etc",ClearPath="etc/itemdropinfo_clearreward.etc";
    private const string RankPath="etc/ranksysteminfo.etc",ParameterPath="etc/(r)serverparameter.etc";
    private const int Budget=1024*1024;
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate=new();
    private Snapshot? _snapshot;
    private sealed record GoldRow(uint Amount,int Variance);
    private sealed record ProbabilityRow(byte Minimum,byte Maximum,uint Probability);
    private sealed record Window(int Down,int Up);
    private sealed record Snapshot(ImmutableDictionary<byte,GoldRow> Levels,decimal NormalRate,string Hash)
    {
        // Drop-kind uses the authorized older random/specific branch. Item-type
        // routing remains a maximum-likelihood policy, not N9 server proof.
        public ImmutableArray<uint> DropKindProbabilities {get;init;}=[];
        public ImmutableArray<uint> DropItemTypeProbabilities {get;init;}=[];
        public ImmutableArray<decimal> DifficultyRates {get;init;}=[];
        public ImmutableArray<decimal> DifficultyItemBonuses {get;init;}=[];
        public decimal SoloPartyRate {get;init;}=1;
        public RankParameters? Rank {get;init;}
        public LocalDungeonEquipmentGenerationParameters? EquipmentGeneration {get;init;}
        public LocalDungeonSpecificCardSource? SpecificItems {get;init;}
        public string GuideHash {get;init;}="";
        public bool AllowZeroGold {get;init;}
        public ImmutableArray<ProbabilityRow> Probabilities {get;init;}=[];
        public ImmutableArray<uint> Rarity {get;init;}=[];
        public ImmutableDictionary<byte,Window> Windows {get;init;}=ImmutableDictionary<byte,Window>.Empty;
        public ImmutableDictionary<byte,uint> MapRates {get;init;}=ImmutableDictionary<byte,uint>.Empty;
        public ImmutableArray<LocalDungeonDropCandidate> Equipment {get;init;}=[];
    }
    internal sealed record RankParameters(string Hash,ImmutableArray<int> Grades,ImmutableArray<decimal> Bonuses)
    {
        internal static RankParameters Parse(string rank,string parameters,string rankHash,string parameterHash)
        {
            if(rank.Length>Budget||parameters.Length>Budget||!ValidHash(rankHash)||!ValidHash(parameterHash))
                throw new InvalidDataException("Card rank parameters exceed bounds or lack source hashes");
            string[] tokens=Tokens(LocalGameplayResourceText.Section(rank,"rank grade"));
            if(tokens.Length is <5 or >10)throw new InvalidDataException("Card rank grade table is incomplete");
            var grades=ImmutableArray.CreateBuilder<int>();int previous=256;
            foreach(string token in tokens)
            {
                if(!int.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out int grade)||grade<0||grade>=previous)
                    throw new InvalidDataException("Card rank grades require descending native byte values");
                grades.Add(grade);previous=grade;
            }
            string[] values=Tokens(LocalGameplayResourceText.Section(parameters,"clear rank exp bonusrate"));
            if(values.Length!=5)throw new InvalidDataException("Card rank requires five PVF bonus slots");
            var bonuses=ImmutableArray.CreateBuilder<decimal>();
            foreach(string value in values)
            {
                if(!decimal.TryParse(value,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal bonus)||bonus<=-1)
                    throw new InvalidDataException("Card rank bonus must retain a positive gold weight");
                bonuses.Add(bonus);
            }
            string identity="ClearGoldRank/v1;declared-grades-only;five-bonus-slots-reversed\n"
                +RankPath+"|"+rankHash.ToUpperInvariant()+"\n"+ParameterPath+"|"+parameterHash.ToUpperInvariant()+"\n"
                +string.Join('|',grades)+"\n"+string.Join('|',bonuses.Select(v=>v.ToString("G29",CultureInfo.InvariantCulture)))+"\n";
            return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),grades.ToImmutable(),bonuses.ToImmutable());
        }
        internal decimal Bonus(byte grade)
        {
            // C46 serializes a grade selected from the native rank vector.
            // Unknown opaque/synthetic bytes cannot manufacture a bonus.
            if(!Grades.Contains(grade))return 0;
            for(int index=0;index<5;index++)if(grade>=Grades[index])return Bonuses[4-index];
            return 0;
        }
    }
    public LocalDungeonCardRewardCatalog(PvfResourceProvider resources)=>_resources=resources;
    public LocalDungeonCardRewardCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items)
        :this(resources){_items=items;}
    private readonly LocalPvfItemTemplates? _items;
    private LocalDungeonCardRewardCatalog(Snapshot snapshot)=>_snapshot=snapshot;
    private Snapshot Current=>Volatile.Read(ref _snapshot)??throw new InvalidOperationException("Dungeon card rewards must be prepared before listening");
    public string Hash=>Current.Hash;
    public int EquipmentCandidateCount=>Current.Equipment.Count(row=>row.Equipment);
    public int StackableCandidateCount=>Current.Equipment.Count(row=>!row.Equipment);
    public int CreatureCandidateCount=>Current.Equipment.Count(row=>row.Creature);
    public int UnsupportedEquipmentCount=>Current.Equipment.Count(row=>row.Equipment&&row.Template is null&&row.Artifact is null);
    public ImmutableArray<uint> DropKindProbabilities=>Current.DropKindProbabilities;
    public ImmutableArray<uint> DropItemTypeProbabilities=>Current.DropItemTypeProbabilities;

    public int Prepare()=>Prepare(default);
    public int Prepare(CancellationToken cancellationToken,int concurrency=6)
    {
        lock(_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(_snapshot is {} ready)return ready.Levels.Count;
            if(_resources is null)throw new InvalidOperationException("Synthetic card snapshot is already prepared");
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            int budget=isClient110?_resources.BudgetPolicy.MaxScriptBytes:Budget;
            string common=_resources.ReadText(CommonPath,budget),clear=_resources.ReadText(ClearPath,budget);
            string commonHash=_resources.Probe(CommonPath).Sha256,clearHash=_resources.Probe(ClearPath).Sha256;
            bool native=_items is not null;
            var equipment=_items is null?ImmutableArray<LocalDungeonDropCandidate>.Empty:PrepareEquipment(_resources,_items,clear,cancellationToken,concurrency);
            string parameters=_resources.ReadText(ParameterPath,budget),parameterHash=_resources.Probe(ParameterPath).Sha256;
            var rank=RankParameters.Parse(_resources.ReadText(RankPath,budget),parameters,
                _resources.Probe(RankPath).Sha256,parameterHash);
            var generation=native?LocalDungeonEquipmentGenerationParameters.Parse(parameters,parameterHash):null;
            var kind=native&&clear.Contains("[drop kind prob]",StringComparison.Ordinal)?ParseUnsigned(clear,"drop kind prob",2):[];
            var specific=!kind.IsEmpty&&kind[0]<10000?LocalDungeonSpecificCardSource.Prepare(_resources,_items!):null;
            var snapshot=Create(common,clear,commonHash,clearHash,equipment,native,rank,generation,specific,isClient110);
            cancellationToken.ThrowIfCancellationRequested();
            Volatile.Write(ref _snapshot,snapshot);
            return snapshot.Levels.Count;
        }
    }

    // Hash arguments identify the original resource bytes, not a hash of decoded text.
    public static LocalDungeonCardRewardCatalog Parse(string common,string clear,string commonHash,string clearHash)
        =>new(Create(common,clear,commonHash,clearHash,[],false));

    internal static LocalDungeonCardRewardCatalog ParseNative(string common,string clear,string commonHash,string clearHash,
        ImmutableArray<LocalDungeonDropCandidate> equipment=default,RankParameters? rank=null,
        LocalDungeonEquipmentGenerationParameters? equipmentGeneration=null,LocalDungeonSpecificCardSource? specificItems=null)
        =>new(Create(common,clear,commonHash,clearHash,equipment.IsDefault?[]:equipment,true,rank,equipmentGeneration,specificItems));

    private static Snapshot Create(string common,string clear,string commonHash,string clearHash,
        ImmutableArray<LocalDungeonDropCandidate> equipment,bool native,RankParameters? rank=null,
        LocalDungeonEquipmentGenerationParameters? equipmentGeneration=null,LocalDungeonSpecificCardSource? specificItems=null,bool isClient110=false)
    {
        int maxLen=isClient110?ResourceBudgetPolicy.Client110MaxScriptBytes:Budget;
        if(common.Length>maxLen || clear.Length>maxLen || !ValidHash(commonHash) || !ValidHash(clearHash))
            throw new InvalidDataException("Card reward resources exceed preparation bounds or lack byte identities");
        string[] values=Tokens(LocalGameplayResourceText.Section(common,"gold drop ref table"));
        if(values.Length is 0 or >765 || values.Length%3!=0)
            throw new InvalidDataException("Card gold table requires complete level/amount/variance rows");
        var levels=ImmutableDictionary.CreateBuilder<byte,GoldRow>();
        for(int at=0;at<values.Length;at+=3)
        {
            if(!byte.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte level) || level==0
                || !uint.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint amount) || !native&&amount==0
                || !int.TryParse(values[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out int variance) || variance is <0 or >99
                || !levels.TryAdd(level,new(amount,variance)))
                throw new InvalidDataException("Card gold table has invalid or repeated level rows");
        }
        string goldSection=LocalGameplayResourceText.Section(clear,"dungeon difficulty gold drop bonusrate");
        decimal[] multipliers;
        if(isClient110&&goldSection.Contains("[dungeon type]",StringComparison.OrdinalIgnoreCase))
        {
            multipliers=LocalDungeonClearRewardSource.ParseTypedGoldDropBonuses(goldSection).ToArray();
        }
        else
        {
            string[] rates=Tokens(goldSection);
            if(rates.Length!=5)throw new InvalidDataException("Card gold resource requires the matching five difficulty multipliers");
            multipliers=new decimal[5];
            for(int index=0;index<rates.Length;index++)
                if(!decimal.TryParse(rates[index],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out multipliers[index]) || (native?multipliers[index]<0:multipliers[index]<=0))
                    throw new InvalidDataException("Card gold difficulty multiplier is invalid");
        }
        decimal soloPartyRate=ParseSoloPartyRate(clear,native);
        var identity=new StringBuilder().Append(Policy).Append('\n').Append(Rules).Append('\n')
            .Append(CommonPath).Append('|').Append(commonHash.ToUpperInvariant()).Append('\n')
            .Append(ClearPath).Append('|').Append(clearHash.ToUpperInvariant()).Append('\n');
        foreach(var pair in levels.OrderBy(row=>row.Key))
            identity.Append("G|").Append(pair.Key.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(pair.Value.Amount.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(pair.Value.Variance.ToString(CultureInfo.InvariantCulture)).Append('\n');
        for(int index=0;index<multipliers.Length;index++)
            identity.Append("D|").Append(index.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(multipliers[index].ToString("G29",CultureInfo.InvariantCulture)).Append('\n');
        identity.Append("S|").Append(soloPartyRate.ToString("G29",CultureInfo.InvariantCulture)).Append('\n');
        if(rank is not null)identity.Append("GR|").Append(rank.Hash).Append('\n');
        var kind=native&&clear.Contains("[drop kind prob]",StringComparison.Ordinal)
            ?ParseUnsigned(clear,"drop kind prob",2):[];
        var itemType=native
            ?ParseUnsigned(clear,"drop item type prob",4):[];
        foreach(uint value in kind)identity.Append("K|").Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if(!kind.IsEmpty)identity.Append("free-drop-kind-reference/v1;first-threshold-fixed10000;random-or-dungeon-item;separate-domains7-8-9\n");
        if(specificItems is not null)identity.Append("specific|").Append(specificItems.Hash).Append('\n');
        foreach(uint value in itemType)identity.Append("T|").Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if(native)identity.Append("free-item-type-fixed10000/v2;one-based;type2-conventional;other-types-empty-no-reroll;uncovered-type1;exclusive-upper-local;draw-domain5\n");
        if(native)identity.Append("normal-free-no-event-goldcard-blank/v1;source-rows-frozen-only\n");
        if(native)identity.Append("ordinary-clear-dungeon-basis-level/v1;zero-basis-legacy-input;gold-and-equipment\n");
        var itemBonuses=native?LocalDungeonClearRewardSource.ParseDifficultyDropBonuses(clear,isClient110):[];
        if(native)identity.Append("free-difficulty-item-bonus/v2;truncate-exploration-before-add;integer-threshold;clamp10000;pvf-five-slots\n");
        if(native)identity.Append("free-map-rate-zero-bypass/v1;preserve-exploration;missing-unchanged\n");
        foreach(decimal bonus in itemBonuses)
            identity.Append("DI|").Append(bonus.ToString("G29",CultureInfo.InvariantCulture)).Append('\n');
        var probabilities=native&&clear.Contains("[drop prob]",StringComparison.Ordinal)?ParseProbabilities(clear):[];
        var rarity=native&&clear.Contains("[basis of rarity dicision]",StringComparison.Ordinal)
            ?ParseRarity(clear):[];
        var windows=native&&clear.Contains("[item drop ref table]",StringComparison.Ordinal)?ParseWindows(clear,isClient110):ImmutableDictionary<byte,Window>.Empty;
        var mapRates=native&&clear.Contains("[reward item rate per map max count]",StringComparison.Ordinal)?ParseMapRates(clear):ImmutableDictionary<byte,uint>.Empty;
        var blankItems=native&&clear.Contains("[gold card blank item]",StringComparison.Ordinal)
            ?ParseBlankItems(clear):[];
        foreach(var row in probabilities)
            identity.Append("P|").Append(row.Minimum).Append('|').Append(row.Maximum).Append('|').Append(row.Probability).Append('\n');
        foreach(uint value in rarity)identity.Append("R|").Append(value).Append('\n');
        // Bind the repaired upper domain only when a profile can pass the
        // fourth column. Current PVF/old plans keep their original identity.
        if(rarity.Length is 8 or 9&&rarity[3]<1_000_000)
            identity.Append(rarity.Length==9
                ?"free-rarity-domain/v2;all-nine-pvf-columns;retain-unavailable-outcomes\n"
                :"free-rarity-domain/v1;all-eight-pvf-columns;retain-unavailable-outcomes\n");
        foreach(var row in windows.OrderBy(pair=>pair.Key))
            identity.Append("W|").Append(row.Key).Append('|').Append(row.Value.Down).Append('|').Append(row.Value.Up).Append('\n');
        foreach(var row in mapRates.OrderBy(pair=>pair.Key))
            identity.Append("M|").Append(row.Key).Append('|').Append(row.Value).Append('\n');
        foreach(var row in blankItems)
            identity.Append("B|").Append(row.Weight).Append('|').Append(row.Item).Append('|').Append(row.Quantity).Append('\n');
        equipment=equipment.OrderBy(row=>row.Id).ToImmutableArray();
        if(!equipment.IsEmpty)identity.Append("free-equipment-retain-unsupported-no-reroll/v3;pvf-grade-window-upper-exclusive-max200-reference;no-wear-level-filter;no-window-fallback\n");
        foreach(var row in equipment)
            identity.Append("E|").Append(row.Id).Append('|').Append(row.Grade).Append('|').Append(row.MinimumLevel)
                .Append('|').Append(row.Rarity).Append('|').Append(row.CreationWeight).Append('|').Append(row.DefinitionHash)
                .Append('|').Append(row.Template?.ResourceHash??"unsupported").Append('\n');
        foreach(var row in equipment.Where(row=>!row.Equipment))
            identity.Append("stackable-card/v1;type1-all-stackables;type3-recipes;one-item;no-equipment-luck|").Append(System.Text.Json.JsonSerializer.Serialize(row)).Append('\n');
        foreach(var row in equipment.Where(row=>row.Creature))
            identity.Append("creature-card/v1;type2-and-type4;type4-no-equipment-luck|").Append(System.Text.Json.JsonSerializer.Serialize(row)).Append('\n');
        foreach(var row in equipment.Where(row=>row.Template?.InitialSealed==true||row.RequiresMagicSeal))
            identity.Append("acquisition|").Append(row.Id).Append('|').Append(row.Template?.InitialSealed==true).Append('|').Append(row.RequiresMagicSeal).Append('\n');
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())));
        if(equipmentGeneration is not null)hash=equipmentGeneration.BindInitialDurability(hash);
        return new(levels.ToImmutable(),multipliers[0],hash){DropKindProbabilities=kind,
            DropItemTypeProbabilities=itemType,DifficultyRates=multipliers.ToImmutableArray(),DifficultyItemBonuses=itemBonuses,
            GuideHash=GuideHash(hash),
            Probabilities=probabilities,Rarity=rarity,Windows=windows,MapRates=mapRates,SoloPartyRate=soloPartyRate,Rank=rank,
            Equipment=equipment,EquipmentGeneration=equipmentGeneration,SpecificItems=specificItems,AllowZeroGold=native};
    }

    public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)=>Plan(run,weightedKills,0);

    public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills,byte rankPoint)=>PlanCore(run,weightedKills,rankPoint,null,null);
    public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills,byte rankPoint,LocalCharacter character,ILocalDungeonLuckPolicy? luck)
        =>PlanCore(run,weightedKills,rankPoint,character,luck);
    private LocalDungeonCardRewardPlan PlanCore(LocalDungeonState run,uint weightedKills,byte rankPoint,LocalCharacter? character,ILocalDungeonLuckPolicy? luck)
    {
        var snapshot=Current;
        // The older clear caller uses the dungeon standard level for gold and
        // item selection. Keep the session character level intact; normalize
        // only this plan and its draws. Zero is the legacy definition sentinel.
        if(run.Definition is {BasisLevel:>0} source)run=run with {RewardLevel=source.BasisLevel};
        // Other quest difficulties remain outside this reward owner. A guide
        // variant must have been explicitly admitted by its frozen resource rows.
        if(run.RunId==Guid.Empty || run.Phase!=LocalDungeonPhase.Ready || !run.DungeonCleared
            || run.Definition is null || run.Definition.Difficulty>=snapshot.DifficultyRates.Length
            ||run.Definition.Difficulty!=0&&!run.Definition.SelectableDifficulties.Contains(run.Definition.Difficulty)
            || weightedKills==0 || !snapshot.Levels.TryGetValue(run.RewardLevel,out var row))
            throw new InvalidDataException("Card gold requires a cleared normal run, supported reward level and committed kill weight");
        bool guide=run.Definition.Difficulty!=0;
        string hash=guide?snapshot.GuideHash:snapshot.Hash;
        try
        {
            // Reconstructed reference order: truncate base and weighted half,
            // apply the float weight, divide the solo share by2 and apply
            // that weight again, then the integer random-percent term.
            // Wide integer intermediates avoid importing old overflow bugs.
            decimal rankBonus=snapshot.Rank?.Bonus(rankPoint)??0m;
            float weight=((float)snapshot.SoloPartyRate*(float)snapshot.DifficultyRates[run.Definition.Difficulty])*(1f+(float)rankBonus);
            ulong basis=(ulong)row.Amount*175/1000;
            ulong half=basis*weightedKills/2;
            uint group=GoldAmount((float)half*weight,snapshot.AllowZeroGold);
            uint piece=GoldAmount(((float)group/2f)*weight,snapshot.AllowZeroGold);
            int variance=Variance(run,weightedKills,hash,row.Variance);
            ulong gold=(ulong)piece*(uint)(100+variance)/100;
            if(gold==0&&!snapshot.AllowZeroGold || gold>uint.MaxValue)throw new InvalidDataException("Card gold result is zero or exceeds native wallet width");
            // A native zero amount is a completed result, not a broken source.
            // Only this newly admitted result gets a new identity; existing
            // positive plans and their draw domains remain byte-for-byte stable.
            bool zeroGold=gold==0;
            if(zeroGold)hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash+"\n"+LocalDungeonSettlementRules.ZeroGoldFreePolicy)));
            // gold-card blank items belong to an event-gated paid-card
            // branch in the reference caller, not normal free-card misses.
            int? multiplier=character is not null&&luck is not null?luck.LookupMultiplier(character.Gameplay.Progression.LuckPoints):null;
            var items=SelectEquipment(snapshot,run,weightedKills,hash,multiplier,out var artifact);
            var proof=character is not null&&luck is not null?LocalDungeonCardLuckRules.Freeze(character,luck,items,template=>
            {
                if(snapshot.SpecificItems?.LuckMetadata(template) is {} specific)return specific;
                var row=snapshot.Equipment.FirstOrDefault(row=>row.Id==template.TemplateId);
                return row is null?null:new(template.TemplateId,row.Grade,row.Rarity);
            }):null;
            return new(zeroGold?LocalDungeonSettlementRules.ZeroGoldFreePolicy:artifact is not null?LocalDungeonCardArtifactRules.FreePolicy:
                items.IsDefaultOrEmpty?(guide?"LocalGuideGold/v1":Policy):NativePolicy,hash,(uint)gold,items){Luck=proof,Artifact=artifact};
        }
        catch(OverflowException error){throw new InvalidDataException("Card gold arithmetic exceeds supported capacity",error);}
    }

    private static uint GoldAmount(float value,bool allowZero)
    {
        if(!float.IsFinite(value)||value<0||!allowZero&&value<1||(double)value>uint.MaxValue)
            throw new InvalidDataException("Card gold stage is zero or exceeds native wallet width");
        return checked((uint)value);
    }
    private static decimal ParseSoloPartyRate(string clear,bool native)
    {
        if(!clear.Contains("[party member drop bonusrate]",StringComparison.Ordinal))return 1;
        string body=LocalGameplayResourceText.Section(clear,"party member drop bonusrate");
        decimal? result=null;var seen=new HashSet<int>();
        foreach(string block in LocalGameplayResourceText.Blocks(body,"dungeon type"))
        {
            string[] values=Tokens(block);
            if(values.Length!=5||!int.TryParse(values[0],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int type)||!seen.Add(type))
                throw new InvalidDataException("Card party rate row is malformed");
            for(int index=1;index<5;index++)
            {
                if(!decimal.TryParse(values[index],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal value)||(native?value<0:value<=0))
                    throw new InvalidDataException("Card party rate must be nonnegative in the native owner");
                if(type==-1&&index==1)result=value;
            }
        }
        return result??throw new InvalidDataException("Card default solo party rate is absent");
    }
    private static int Variance(LocalDungeonState run,uint weightedKills,string hash,int maximum)
    {
        if(maximum==0)return 0;
        Span<byte> input=stackalloc byte[61];
        run.RunId.TryWriteBytes(input[..16]);BinaryPrimitives.WriteUInt32LittleEndian(input[16..],run.Seed);
        input[20]=run.RewardLevel;BinaryPrimitives.WriteUInt32LittleEndian(input[21..],weightedKills);
        Convert.FromHexString(hash).CopyTo(input[25..57]);
        ulong upper=checked((ulong)(maximum*2+1)),threshold=unchecked(0UL-upper)%upper;
        for(uint attempt=0;attempt<16;attempt++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(input[57..],attempt);
            ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
            if(sample>=threshold)return checked((int)(sample%upper))-maximum;
        }
        throw new InvalidDataException("Card gold sampling exhausted its bounded attempts");
    }
    private static ImmutableArray<ProbabilityRow> ParseProbabilities(string clear)
    {
        string body=LocalGameplayResourceText.Section(clear,"drop prob");
        var match=Regex.Match(body,"`default`(?<values>[^`]+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!match.Success)throw new InvalidDataException("Card reward default probability profile is absent");
        string[] values=Tokens(match.Groups["values"].Value);
        if(values.Length==0||values.Length%4!=0)throw new InvalidDataException("Card reward probability rows are incomplete");
        var rows=ImmutableArray.CreateBuilder<ProbabilityRow>();int next=1;
        for(int at=0;at<values.Length;at+=4)
        {
            if(!byte.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte minimum)
                ||!byte.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out byte maximum)
                ||!uint.TryParse(values[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out uint probability)
                ||minimum!=next||maximum<minimum||probability>10000)
                throw new InvalidDataException("Card reward probability row is invalid");
            rows.Add(new(minimum,maximum,probability));next=checked((int)maximum+1);
        }
        return rows.ToImmutable();
    }
    private static ImmutableArray<uint> ParseUnsigned(string clear,string tag,int expected)
    {
        string[] values=Tokens(LocalGameplayResourceText.Section(clear,tag));
        if(values.Length!=expected||values.Any(value=>!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("Card reward section is incomplete: "+tag);
        return values.Select(value=>uint.Parse(value,NumberStyles.None,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static ImmutableArray<uint> ParseRarity(string clear)
    {
        string[] values=Tokens(LocalGameplayResourceText.Section(clear,"basis of rarity dicision"));
        if(values.Length is not (8 or 9)||values.Any(value=>!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("Card reward rarity requires eight or nine cumulative thresholds");
        var rarity=values.Select(value=>uint.Parse(value,NumberStyles.None,CultureInfo.InvariantCulture)).ToImmutableArray();
        uint maximum=(uint)(1_000_000+rarity.Length-4);
        if(rarity.Any(value=>value>maximum)||!rarity.SequenceEqual(rarity.Order())||rarity[^1]<1_000_000)
            throw new InvalidDataException("Card reward rarity requires ordered cumulative thresholds");
        return rarity;
    }
    private static ImmutableDictionary<byte,Window> ParseWindows(string clear,bool isClient110=false)
    {
        string[] values=Tokens(LocalGameplayResourceText.Section(clear,"item drop ref table"));
        if(values.Length==0||values.Length%3!=0)throw new InvalidDataException("Card reward item windows are incomplete");
        var result=ImmutableDictionary.CreateBuilder<byte,Window>();
        for(int at=0;at<values.Length;at+=3)
        {
            if(!byte.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte level)
                ||!int.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out int down)
                ||down is <0 or >255
                ||!int.TryParse(values[at+2],isClient110?NumberStyles.AllowLeadingSign:NumberStyles.None,CultureInfo.InvariantCulture,out int up)
                ||(isClient110?up is <-255 or >255:up is <0 or >255)
                ||level==0||!result.TryAdd(level,new(down,up)))
                throw new InvalidDataException("Card reward item window is invalid");
        }
        return result.ToImmutable();
    }
    private static ImmutableDictionary<byte,uint> ParseMapRates(string clear)
    {
        string[] values=Tokens(LocalGameplayResourceText.Section(clear,"reward item rate per map max count"));
        if(values.Length==0||values.Length%2!=0)throw new InvalidDataException("Card reward map rate rows are incomplete");
        var result=ImmutableDictionary.CreateBuilder<byte,uint>();
        for(int at=0;at<values.Length;at+=2)
        {
            if(!byte.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte count)
                ||!uint.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint rate)
                ||count==0||rate>10000||!result.TryAdd(count,rate))
                throw new InvalidDataException("Card reward map rate row is invalid");
        }
        return result.ToImmutable();
    }
    private static ImmutableArray<LocalDungeonDropCandidate> PrepareEquipment(PvfResourceProvider resources,LocalPvfItemTemplates items,string clear,CancellationToken cancellationToken,int concurrency)
    {
        var index=resources.ReadCommerceIndex("equipment").Entries;
        var candidates=ImmutableArray.CreateBuilder<LocalDungeonDropCandidate>();
        ResourcePreparationBatch.Run(LocalDungeonPaidCardEquipmentIds.Values,id=>
        {
            if(!index.TryGetValue(id,out string? path))return null;
            try{return LocalDungeonDropCatalog.ReadEquipmentCandidate(resources,id,path);}
            catch(InvalidDataException){return null;}
        },row=>
        {
            if(row is not null)candidates.Add(row);
        },cancellationToken,concurrency);
        // Register once on the owner; repeated 32-item publications copied the
        // complete growing template map and reparsed rejected candidates.
        items.Prepare(candidates.Where(row=>row.Template is not null).Select(row=>row.Id));
        for(int at=0;at<candidates.Count;at++)candidates[at]=LocalDungeonDropCatalog.PreparedCandidate(candidates[at],items);
        var known=candidates.Select(row=>row.Id).ToHashSet();
        candidates.AddRange(PrepareCreatureCandidates(resources).Where(row=>known.Add(row.Id)));
        if(NeedsStackableCandidates(clear))
            candidates.AddRange(PrepareStackableCandidates(resources,items).Where(row=>known.Add(row.Id)));
        return candidates.Where(row=>row.CreationWeight>0).ToImmutableArray();
    }
    private static ImmutableArray<LocalDungeonPaidCardItemReward> SelectEquipment(Snapshot snapshot,LocalDungeonState run,
        uint weightedKills,string hash,int? multiplier,out LocalDungeonCardArtifactReward? artifact)
    {
        artifact=null;
        // The older wrapper compares only the first kind threshold against
        // a fixed10000 roll; its second value does not normalize the domain.
        // Preserve the existing local exclusive endpoint and independent draw
        // domains. An empty specific pool stays empty, never random equipment.
        if(!snapshot.DropKindProbabilities.IsEmpty&&Sample(run,weightedKills,hash,7)%10000>=snapshot.DropKindProbabilities[0])
            return SelectSpecific(snapshot,run,weightedKills,hash);
        if(snapshot.Probabilities.IsEmpty||snapshot.Windows.IsEmpty)return default;
        var probability=snapshot.Probabilities.FirstOrDefault(row=>run.RewardLevel>=row.Minimum&&run.RewardLevel<=row.Maximum);
        if(probability is null)return default;
        int roomCount=LocalDungeonNavigation.OrderedRooms(run.Definition!).Length;
        // The older caller scales only a nonzero table result. Zero keeps
        // exploration intact; it is not a zero-percent equipment chance.
        uint mapRate=snapshot.MapRates.TryGetValue(checked((byte)Math.Min(byte.MaxValue,roomCount)),out uint rate)&&rate!=0?rate:10000;
        // Reconstructed-reference inference: difficulty adds probability points
        // after truncating exploration scaling. Clamp the bonus first to avoid overflow
        // for valid large PVF decimals; no N9 random-function proof is claimed.
        decimal exploration=roomCount==0?0:Math.Min(1m,(decimal)run.Visited.Count/roomCount);
        decimal bonus=Math.Min(10000m,snapshot.DifficultyItemBonuses[run.Definition!.Difficulty]);
        decimal basis=decimal.Truncate(probability.Probability*mapRate/10000m*exploration);
        decimal chance=decimal.Truncate(Math.Min(10000m,basis+bonus));
        if(chance<=0)return default;
        ulong sample=Sample(run,weightedKills,hash,0);
        if(sample%10000>=chance)return default;
        // Older _itemTypeVerify admits all non-stackables in type2, and
        // creature items in type4. Keep both weighted memberships; an empty
        // or unsupported outcome never rerolls into ordinary equipment.
        int itemType=SelectItemType(snapshot.DropItemTypeProbabilities,Sample(run,weightedKills,hash,5));
        if(snapshot.Equipment.IsEmpty)return default;
        uint roll=checked((uint)(Sample(run,weightedKills,hash,1)%1_000_000));int rarity=0;
        while(rarity<snapshot.Rarity.Length&&roll>=(itemType==2&&multiplier is int value
            ?LocalDungeonLuckRules.Threshold(snapshot.Rarity,0,rarity,value,snapshot.Rarity.Length):snapshot.Rarity[rarity]))rarity++;
        if(rarity>=snapshot.Rarity.Length)return default;
        if(!snapshot.Windows.TryGetValue(run.RewardLevel,out var window))return default;
        // Use the same PVF grade interval as ordinary ground equipment. An
        // acquired item's minimum level remains its wear restriction, not a
        // second chance filter. Missing resource rows cannot invent a window.
        var pool=snapshot.Equipment.Where(row=>MatchesCardType(row,itemType)&&row.Rarity==rarity&&row.Grade>=Math.Max(1,run.RewardLevel-window.Down)
            &&row.Grade<Math.Min(201,run.RewardLevel+window.Up)).ToArray();
        ulong total=0;foreach(var row in pool)total=checked(total+row.CreationWeight);
        if(total==0)return default;
        ulong pick=Sample(run,weightedKills,hash,2)%total;LocalDungeonDropCandidate? chosen=null;
        foreach(var row in pool){if(pick<row.CreationWeight){chosen=row;break;}pick-=row.CreationWeight;}
        // Unsupported instances keep their original domain. A selected but
        // unavailable item is not another opportunity to draw a blank item.
        uint quality=checked((uint)(Sample(run,weightedKills,hash,3)%999_999_998)+1);
        if(chosen?.Artifact is {} special)
        {artifact=new(special,quality);return default;}
        if(chosen?.Template is not {} template)return default;
        bool stackable=template.Kind==LocalItemKind.Stackable;
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UnixEpoch,stackable?0:quality);
        if(!stackable&&snapshot.EquipmentGeneration is {DamagedEquipmentRatio:<100} generation)
            grant=grant with {Attributes=grant.Attributes with {Durability=generation.RollInitialDurability(template.MaximumDurability,
                bound=>Sample(run,weightedKills,generation.BindInitialDurability(hash),6)%bound)}};
        return [new(template,grant.Attributes,grant.Raw119,[]){StackCount=stackable?1u:null}];
    }
    private static ImmutableArray<LocalDungeonPaidCardItemReward> SelectSpecific(Snapshot snapshot,LocalDungeonState run,
        uint weightedKills,string hash)
    {
        var template=snapshot.SpecificItems?.Select(run.Definition!.Id,checked((uint)(Sample(run,weightedKills,hash,8)%100)));
        if(template is null)return default;
        bool stackable=template.Kind==LocalItemKind.Stackable;
        uint quality=stackable?0:checked((uint)(Sample(run,weightedKills,hash,9)%999_999_998)+1);
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UnixEpoch,quality);
        if(!stackable&&snapshot.EquipmentGeneration is {DamagedEquipmentRatio:<100} generation)
            grant=grant with {Attributes=grant.Attributes with {Durability=generation.RollInitialDurability(template.MaximumDurability,
                bound=>Sample(run,weightedKills,generation.BindInitialDurability(hash),6)%bound)}};
        return [new(template,grant.Attributes,grant.Raw119,[]){StackCount=stackable?1u:null}];
    }
    private static int SelectItemType(ImmutableArray<uint> weights,ulong sample)
    {
        // Preserve the existing local [0,10000) random boundary. The older
        // reference's inclusive RNG endpoint is not confirmed for N9.
        ulong pick=sample%10_000;
        for(int index=0;index<weights.Length;index++)
        {
            if(pick<weights[index])return index+1;
            pick-=weights[index];
        }
        return 1;
    }
    private static ulong Sample(LocalDungeonState run,uint weightedKills,string hash,uint attempt)
    {
        Span<byte> input=stackalloc byte[61];run.RunId.TryWriteBytes(input[..16]);BinaryPrimitives.WriteUInt32LittleEndian(input[16..],run.Seed);
        input[20]=run.RewardLevel;BinaryPrimitives.WriteUInt32LittleEndian(input[21..],weightedKills);
        Convert.FromHexString(hash).CopyTo(input[25..57]);BinaryPrimitives.WriteUInt32LittleEndian(input[57..],attempt);
        return BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
    }
    private static string[] Tokens(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static ImmutableArray<LocalDungeonClearRewardSource.BlankCardItem> ParseBlankItems(string clear)
    {
        string body=LocalGameplayResourceText.Section(clear,"gold card blank item");
        if(string.IsNullOrWhiteSpace(body))return [];
        string[] values=Tokens(body);
        if(values.Length%3!=0||values.Length>768)throw new InvalidDataException("Gold card blank item rows are incomplete");
        var rows=ImmutableArray.CreateBuilder<LocalDungeonClearRewardSource.BlankCardItem>(values.Length/3);
        for(int at=0;at<values.Length;at+=3)
        {
            if(!uint.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint weight)
                ||!uint.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint item)
                ||!uint.TryParse(values[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out uint quantity)
                ||weight==0||item==0||quantity==0)
                throw new InvalidDataException("Gold card blank item row is invalid");
            rows.Add(new(weight,item,quantity));
        }
        return rows.ToImmutable();
    }
    private static bool ValidHash(string hash)=>hash is {Length:64} && hash.All(Uri.IsHexDigit);
    private static string GuideHash(string hash)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("LocalGuideGold/v1\nresource-enabled-difficulty;"+Rules+"\n"+hash)));
}
