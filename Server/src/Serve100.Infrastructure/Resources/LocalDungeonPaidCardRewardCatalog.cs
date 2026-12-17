using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalDungeonPaidCardProbabilityRow(byte Minimum,byte Maximum,uint Probability,uint SpecialGroup);
public sealed record LocalDungeonPaidCardPoolInfo(int Candidates,ulong CreationWeight,int Supported,ulong UnsupportedCreationWeight);

/// <summary>Explicit normal local policy over matching PVF values, not reconstructed native server selection.
/// All source weights, profiles and special declarations remain frozen. Unsupported draws are unavailable,
/// never rerolled or charged. Prepare borrows the shared provider; Plan reads only the immutable snapshot.</summary>
public sealed class LocalDungeonPaidCardRewardCatalog : ILocalDungeonPaidCardRewardCatalog
{
    public const string Policy="LocalNormalPaid/v1";
    private const string Rules="normal-prepared-runs;normal-paid-profile1-event-reference/v1;pvf-level-domain;dungeon-basis-level/v1;zero-basis-legacy-input;pvf-grade-window-upper-exclusive-max200-reference;no-wear-level-filter;"
        +"creation-rate-parts10000;rarity-domain1000000;retain-unsupported-weights;no-reroll-no-blank-bonus;"
        +"unavailable-no-charge;ordinary-free-no-random-detail;one-item;paid-gold-zero-reference/v2;"
        +"item-type-fixed10000/v2;one-based;type2-conventional;other-types-unavailable;uncovered-type1;exclusive-upper-local;"
        +"difficulty-item-bonus/v2;truncate-creation-before-add;integer-threshold;clamp10000;pvf-five-slots;"
        +"drop-kind-first-fixed10000/v1;specific-dungeon-item-fixed100-reference;separate-kind-domain;sha256-run-seed-level-weight-rule";
    private const string CommonPath="etc/itemdropinfo_common.etc",ClearPath="etc/itemdropinfo_clearreward.etc";
    private const int Budget=1024*1024,MaximumCandidates=16384,MaximumDefinitions=4096;
    private readonly PvfResourceProvider? _resources;
    private readonly LocalPvfItemTemplates? _items;
    private readonly object _gate=new();
    private Snapshot? _snapshot;
    private sealed record GoldRow(uint Amount,int Variance);
    private sealed record Window(int Down,int Up);
    private sealed record Snapshot(string Hash,ImmutableDictionary<byte,uint> Costs,
        ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>> Pools,ImmutableArray<uint> Rarity,
        uint CreateRateParts,ImmutableDictionary<string,ImmutableArray<LocalDungeonPaidCardProbabilityRow>> Profiles,
        ImmutableDictionary<string,string> SpecialRules,ImmutableDictionary<(uint,byte),LocalDungeonDefinition> Definitions,
        int Candidates,int Unsupported)
    {
        public LocalDungeonPaidCardGroupSource? Groups {get;init;}
        public int StackableCandidates {get;init;}
        public ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>> StackablePools {get;init;}=ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>>.Empty;
        public ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>> RecipePools {get;init;}=ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>>.Empty;
        public int CreatureCandidates {get;init;}
        public ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>> CreaturePools {get;init;}=ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>>.Empty;
        public ImmutableArray<uint> DropKinds {get;init;}=[];
        public LocalDungeonSpecificCardSource? SpecificItems {get;init;}
        public string KindHash {get;init;}="";
        public ImmutableArray<uint> ItemTypes {get;init;}=[];
        public ulong ItemTypeWeight {get;init;}
        public ImmutableArray<decimal> DifficultyItemBonuses {get;init;}=[];
        public LocalDungeonEquipmentGenerationParameters? EquipmentGeneration {get;init;}
    }
    private Snapshot Current=>Volatile.Read(ref _snapshot)??throw new InvalidOperationException("Paid card rewards must be prepared before listening");
    public LocalDungeonPaidCardRewardCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {_resources=resources;_items=items;}
    private LocalDungeonPaidCardRewardCatalog(Snapshot snapshot)=>_snapshot=snapshot;
    public string Hash=>Current.Hash;
    public int PoolCount=>Current.Candidates;
    public int UnsupportedCount=>Current.Unsupported;
    public int CreatureCandidateCount=>Current.CreatureCandidates;
    public int StackableCandidateCount=>Current.StackableCandidates;
    public int SpecificGroupCount=>Current.Groups?.GroupCount??0;
    public int SpecificGroupTemplateCount=>Current.Groups?.TemplateCount??0;
    public ImmutableArray<uint> DropKindProbabilities=>Current.DropKinds;
    public ImmutableArray<uint> DropItemTypeProbabilities=>Current.ItemTypes;
    public ImmutableDictionary<string,ImmutableArray<LocalDungeonPaidCardProbabilityRow>> Profiles=>Current.Profiles;
    public ImmutableDictionary<string,string> PreservedSpecialRules=>Current.SpecialRules;
    public uint Price(byte level)=>Current.Costs.TryGetValue(level,out uint price)
        ?price:throw new InvalidDataException("Paid card price requires a prepared PVF reward level");

    public int Prepare(IEnumerable<LocalDungeonDefinition> definitions)
    {
        lock(_gate)
        {
            if(_snapshot is {} ready)return ready.Candidates;
            if(_resources is null||_items is null)throw new InvalidOperationException("Synthetic paid card snapshot is already prepared");
            // Wisdom's same-maze pillar variants have no result board/card
            // owner. They must not enter the ordinary paid-card identity map.
            var frozen=Definitions(definitions.Where(definition=>definition.UsesOrdinaryRewards&&definition.Id!=LocalWisdomRules.Dungeon));
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            int budget=isClient110?_resources.BudgetPolicy.MaxScriptBytes:Budget;
            string common=_resources.ReadText(CommonPath,budget),clear=_resources.ReadText(ClearPath,budget);
            string commonHash=_resources.Probe(CommonPath).Sha256,clearHash=_resources.Probe(ClearPath).Sha256;
            var index=_resources.ReadCommerceIndex("equipment").Entries;
            var candidates=ImmutableArray.CreateBuilder<LocalDungeonDropCandidate>(LocalDungeonPaidCardEquipmentIds.Values.Length);
            foreach(var batch in LocalDungeonPaidCardEquipmentIds.Values.Chunk(32))
            {
                var parsed=new List<LocalDungeonDropCandidate>(batch.Length);
                foreach(uint id in batch)
                {
                    if(!index.TryGetValue(id,out string? path))
                    {
                        if(isClient110)continue;
                        throw new InvalidDataException("Paid card compatibility equipment is absent: "+id);
                    }
                    string script=_resources.ReadText(path,budget);
                    try
                    {
                        RequireConventionalType(script);
                        parsed.Add(LocalDungeonDropCatalog.ReadEquipmentCandidate(_resources,id,path,script));
                    }
                    catch(InvalidDataException) when(isClient110) { }
                }
                // Unsupported candidates remain in the snapshot with their original weights.
                // Only the centralized ordinary creation owner prepares supported templates.
                _items.Prepare(parsed.Where(row=>row.Template is not null).Select(row=>row.Id));
                foreach(var row in parsed)
                    candidates.Add(LocalDungeonDropCatalog.PreparedCandidate(row,_items));
            }
            var known=candidates.Select(row=>row.Id).ToHashSet();
            candidates.AddRange(LocalDungeonCardRewardCatalog.PrepareCreatureCandidates(_resources).Where(row=>known.Add(row.Id)));
            if(LocalDungeonCardRewardCatalog.NeedsStackableCandidates(clear))
                candidates.AddRange(LocalDungeonCardRewardCatalog.PrepareStackableCandidates(_resources,_items).Where(row=>known.Add(row.Id)));
            var kinds=ParseDropKinds(clear);
            var specific=!kinds.IsEmpty&&kinds[0]<10000?LocalDungeonSpecificCardSource.Prepare(_resources,_items):null;
            var profiles=ProbabilityProfiles(clear);
            var groups=LocalDungeonPaidCardGroupSource.Prepare(_resources,_items,clear,clearHash,frozen,profiles.GetValueOrDefault("event",[]));
            var snapshot=Create(common,clear,commonHash,clearHash,candidates,frozen,
                LocalDungeonEquipmentGenerationParameters.Prepare(_resources),specific,groups,isClient110);
            Volatile.Write(ref _snapshot,snapshot);return snapshot.Candidates;
        }
    }

    public static LocalDungeonPaidCardRewardCatalog Parse(string common,string clear,string commonHash,string clearHash,
        IEnumerable<LocalDungeonDropCandidate> candidates,IEnumerable<LocalDungeonDefinition> definitions,
        LocalDungeonEquipmentGenerationParameters? equipmentGeneration=null)
        =>new(Create(common,clear,commonHash,clearHash,candidates,Definitions(definitions),equipmentGeneration));

    internal static LocalDungeonPaidCardRewardCatalog ParseNative(string common,string clear,string commonHash,string clearHash,
        IEnumerable<LocalDungeonDropCandidate> candidates,IEnumerable<LocalDungeonDefinition> definitions,
        LocalDungeonSpecificCardSource? specificItems=null,LocalDungeonEquipmentGenerationParameters? equipmentGeneration=null,LocalDungeonPaidCardGroupSource? groups=null)
        =>new(Create(common,clear,commonHash,clearHash,candidates,Definitions(definitions),equipmentGeneration,specificItems,groups));

    public LocalDungeonPaidCardPoolInfo PoolInfo(byte level,int rarity)=>PoolInfo(Current.Pools,level,rarity);
    public LocalDungeonPaidCardPoolInfo CreaturePoolInfo(byte level,int rarity)=>PoolInfo(Current.CreaturePools,level,rarity);
    public LocalDungeonPaidCardPoolInfo ItemTypePoolInfo(byte level,int rarity,int itemType)=>PoolInfo(TypePools(Current,itemType),level,rarity);
    private static ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>> TypePools(Snapshot source,int itemType)
        =>itemType switch {1=>source.StackablePools,2=>source.Pools,3=>source.RecipePools,4=>source.CreaturePools,_=>throw new InvalidDataException("Card item type is outside its native four columns")};
    private static LocalDungeonPaidCardPoolInfo PoolInfo(ImmutableDictionary<(byte,int),ImmutableArray<LocalDungeonDropCandidate>> pools,byte level,int rarity)
    {
        if(!pools.TryGetValue((level,rarity),out var pool))throw new InvalidDataException("Paid card pool is outside prepared level or rarity");
        ulong total=0,unsupported=0;int supported=0;
        foreach(var row in pool)
        {total=checked(total+row.CreationWeight);if(row.Template is null&&row.Artifact is null)unsupported=checked(unsupported+row.CreationWeight);else supported++;}
        return new(pool.Length,total,supported,unsupported);
    }

    public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)=>PlanCore(run,weightedKills,null,null);
    public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills,LocalCharacter character,ILocalDungeonLuckPolicy? luck)
        =>PlanCore(run,weightedKills,character,luck);
    private LocalDungeonPaidCardRewardPlan PlanCore(LocalDungeonState run,uint weightedKills,LocalCharacter? character,ILocalDungeonLuckPolicy? luck)
    {
        var snapshot=Current;
        // The same standard level selects the probability, equipment window
        // and commission in the older caller. Do not overwrite session state.
        if(run.Definition is {BasisLevel:>0} source)run=run with {RewardLevel=source.BasisLevel};
        if(run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared||weightedKills==0
            ||!snapshot.Costs.ContainsKey(run.RewardLevel)||run.Definition is not {} definition
            ||definition.Difficulty>=snapshot.DifficultyItemBonuses.Length
            ||!snapshot.Definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)||!prepared.MatchesPreparedVariant(definition))
            throw new InvalidDataException("Paid card requires a cleared prepared normal run and committed kill weight");
        LocalDungeonPaidCardRewardPlan WithLuck(LocalDungeonPaidCardRewardPlan plan,LocalDungeonDropCandidate? selected=null)
        {
            if(character is null||luck is null)return plan;
            return plan with {Luck=LocalDungeonCardLuckRules.Freeze(character,luck,plan.Items,template=>
                snapshot.SpecificItems?.LuckMetadata(template)??snapshot.Groups?.LuckMetadata(template)??(selected is null?null:new(template.TemplateId,selected.Grade,selected.Rarity)))};
        }
        LocalDungeonPaidCardRewardPlan Unavailable(string reason)=>WithLuck(new(Policy,snapshot.Hash,0,0,[],reason));
        // The reference wrapper chooses random/specific before reading the
        // random branch's probability, type or special-group profile. Keep a
        // separate local draw domain so unchanged random plans retain their
        // counter order; this is not the authenticated N9 random stream.
        if(!snapshot.DropKinds.IsEmpty)
        {
            var kind=new StableDraw(run,weightedKills,snapshot.KindHash);
            if(kind.Next(10000)>=snapshot.DropKinds[0])
            {
                var specificTemplate=snapshot.SpecificItems?.Select(definition.Id,checked((uint)kind.Next(100)));
                if(specificTemplate is null)return Unavailable("paid-card-specific-unavailable");
                return WithLuck(new(LocalDungeonSettlementRules.SpecificPaidPolicy,snapshot.Hash,snapshot.Costs[run.RewardLevel],0,
                    [CreateItem(snapshot,run,weightedKills,specificTemplate,kind)]));
            }
        }
        // The pinned ordinary caller uses profile index1/event for the
        // paid row, independently of the separate active-event branches.
        if(!snapshot.Profiles.TryGetValue("event",out var profileRows))return Unavailable("paid-card-profile-unavailable:event");
        var profile=profileRows.Single(row=>run.RewardLevel>=row.Minimum&&run.RewardLevel<=row.Maximum);
        var random=new StableDraw(run,weightedKills,snapshot.Hash);
        // Explicit reconstructed-reference inference, not a recovered N9 roll.
        // Keep the existing draw domain and counter sequence; add the PVF
        // difficulty points after truncating creation scaling and saturate at certainty.
        decimal bonus=Math.Min(10000m,snapshot.DifficultyItemBonuses[definition.Difficulty]);
        decimal basis=decimal.Truncate((decimal)profile.Probability*snapshot.CreateRateParts/10000m);
        decimal threshold=decimal.Truncate(Math.Min(10000m,basis+bonus))*10000m;
        if(random.Next(100000000)>=threshold)
            return Unavailable("paid-card-not-created");
        if(profile.SpecialGroup!=0)
        {
            if(snapshot.Groups is null)return Unavailable("paid-card-group-source-unavailable");
            var choice=snapshot.Groups.Select(definition.Id,profile.SpecialGroup,random.Next,out string reason);
            if(choice is null)return Unavailable(reason);
            return WithLuck(new(LocalDungeonSettlementRules.GroupPaidPolicy,snapshot.Hash,snapshot.Costs[run.RewardLevel],0,
                [CreateItem(snapshot,run,weightedKills,choice.Template,random,choice.Quantity)]));
        }
        if(snapshot.ItemTypeWeight==0)return Unavailable("paid-card-empty-item-type-domain");
        // The reference uses a fixed 10000 draw and defaults to type1 when
        // no cumulative threshold matches. Do not normalize partial tables
        // or transfer excess later-column weight into earlier categories.
        // The existing local exclusive endpoint is retained, not N9-proven.
        ulong typePick=random.Next(10_000);int itemType=1;
        for(int index=0;index<snapshot.ItemTypes.Length;index++)
        {uint weight=snapshot.ItemTypes[index];if(typePick<weight){itemType=index+1;break;}typePick-=weight;}
        // The pinned table predicate admits non-stackable creature items
        // through type2 and creature-only type4; type1 contains all stackables,
        // type3 only recipes. Absent legacy sources stay no-charge outcomes.
        if((itemType is 1 or 3)&&snapshot.StackableCandidates==0||itemType==4&&snapshot.CreatureCandidates==0)
            return Unavailable("paid-card-unsupported-item-type:"+itemType.ToString(CultureInfo.InvariantCulture));
        uint roll=checked((uint)random.Next(1000000));int rarity=0;
        int? multiplier=character is not null&&luck is not null?luck.LookupMultiplier(character.Gameplay.Progression.LuckPoints):null;
        while(rarity<snapshot.Rarity.Length&&roll>=(itemType==2&&multiplier is int value
            ?LocalDungeonLuckRules.Threshold(snapshot.Rarity,0,rarity,value,snapshot.Rarity.Length):snapshot.Rarity[rarity]))rarity++;
        if(rarity>=snapshot.Rarity.Length)return Unavailable("paid-card-empty-rarity-pool");
        var pool=TypePools(snapshot,itemType)[(run.RewardLevel,rarity)];
        if(pool.IsEmpty)return Unavailable("paid-card-empty-rarity-pool");
        ulong total=0;
        foreach(var row in pool)total=checked(total+row.CreationWeight);
        ulong weighted=random.Next(total);LocalDungeonDropCandidate? selected=null;
        foreach(var row in pool)
        {if(weighted<row.CreationWeight){selected=row;break;}weighted-=row.CreationWeight;}
        if(selected is null)throw new InvalidDataException("Paid card weights are inconsistent");
        if(selected.Artifact is {} artifact)
            return WithLuck(new(LocalDungeonCardArtifactRules.PaidPolicy,snapshot.Hash,snapshot.Costs[run.RewardLevel],0,[])
                {Artifact=new(artifact,checked((uint)random.Next(999999998)+1))});
        if(selected.Template is not {} template)return Unavailable("paid-card-unsupported-instance:"+selected.Id.ToString(CultureInfo.InvariantCulture));
        var item=CreateItem(snapshot,run,weightedKills,template,random);
        // The older normal clear caller clears goldCardItems[0]'s amount
        // before generating the paid item. Common gold belongs to the free
        // reward, not a rebate on this card. Existing receipts are unchanged.
        return WithLuck(new(template.Kind==LocalItemKind.Stackable?LocalDungeonSettlementRules.RandomPaidStackablePolicy:Policy,
            snapshot.Hash,snapshot.Costs[run.RewardLevel],0,[item]),selected);
    }

    private static LocalDungeonPaidCardItemReward CreateItem(Snapshot snapshot,LocalDungeonState run,uint weightedKills,
        LocalItemTemplate template,StableDraw random,uint quantity=1)
    {
        bool stackable=template.Kind==LocalItemKind.Stackable;
        uint quality=stackable?0:checked((uint)random.Next(999999998)+1);
        var grant=LocalGiftBoxRules.Grant(template,quantity,DateTimeOffset.UnixEpoch,quality);
        if(!stackable&&snapshot.EquipmentGeneration is {DamagedEquipmentRatio:<100} generation)
        {
            var initial=new StableDraw(run,weightedKills,generation.BindInitialDurability(snapshot.Hash));
            grant=grant with {Attributes=grant.Attributes with {Durability=generation.RollInitialDurability(template.MaximumDurability,initial.Next)}};
        }
        return new(template,grant.Attributes,grant.Raw119,[]){StackCount=stackable?quantity:null};
    }

    private static Snapshot Create(string common,string clear,string commonHash,string clearHash,
        IEnumerable<LocalDungeonDropCandidate> candidates,ImmutableArray<LocalDungeonDefinition> definitions,
        LocalDungeonEquipmentGenerationParameters? equipmentGeneration=null,LocalDungeonSpecificCardSource? specificItems=null,LocalDungeonPaidCardGroupSource? groups=null,bool isClient110=false)
    {
        int maxLen=isClient110?ResourceBudgetPolicy.Client110MaxScriptBytes:Budget;
        if(common.Length>maxLen||clear.Length>maxLen||!HashValid(commonHash)||!HashValid(clearHash))
            throw new InvalidDataException("Paid card tables exceed bounds or lack original byte identities");
        var gold=ImmutableDictionary.CreateBuilder<byte,GoldRow>();
        string[] goldTokens=Tokens(common,"gold drop ref table");Rows(goldTokens.Length,3);
        for(int at=0;at<goldTokens.Length;at+=3)
        {
            byte level=Level(goldTokens[at]);uint amount=Positive(goldTokens[at+1]);int variance=Integer(goldTokens[at+2],0,99);
            if(!gold.TryAdd(level,new(amount,variance)))throw new InvalidDataException("Repeated paid card gold level");
        }
        var costs=ImmutableDictionary.CreateBuilder<byte,uint>();
        string[] costTokens=Tokens(clear,"gold card cost table");Rows(costTokens.Length,2);
        for(int at=0;at<costTokens.Length;at+=2)
            if(!costs.TryAdd(Level(costTokens[at]),Positive(costTokens[at+1])))throw new InvalidDataException("Repeated paid card price level");
        var windows=ImmutableDictionary.CreateBuilder<byte,Window>();
        string[] rangeTokens=Tokens(clear,"item drop ref table");Rows(rangeTokens.Length,3);
        for(int at=0;at<rangeTokens.Length;at+=3)
            if(!windows.TryAdd(Level(rangeTokens[at]),new(Integer(rangeTokens[at+1],0,255),
                isClient110?SignedInteger(rangeTokens[at+2],-255,255):Integer(rangeTokens[at+2],0,255))))
                throw new InvalidDataException("Repeated paid card window level");
        int maximum=gold.Keys.Max();
        if(maximum<100||costs.Count!=maximum||windows.Count!=maximum||gold.Count!=maximum)
            throw new InvalidDataException("Paid card PVF level tables must share a complete domain including level1..100");
        for(int level=1;level<=maximum;level++)
            if(!gold.ContainsKey((byte)level)||!costs.ContainsKey((byte)level)||!windows.ContainsKey((byte)level))
                throw new InvalidDataException("Paid card PVF level tables are incomplete");
        var rarity=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(clear,"basis of rarity dicision"));
        int rarityColumns=rarity.Length switch
        {
            8=>8,9=>9,_=>throw new InvalidDataException("Paid card rarity requires eight or nine cumulative thresholds")
        };
        if(rarity.Any(value=>value<0||value>1_000_000+rarityColumns-4)||!rarity.SequenceEqual(rarity.Order())||rarity[^1]<1000000)
            throw new InvalidDataException("Paid card rarity requires ordered cumulative thresholds");
        string[] create=Tokens(clear,"gold card create rate");
        if(create.Length!=1||!decimal.TryParse(create[0],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal createRate)
            ||createRate is <0 or >1||createRate*10000!=decimal.Truncate(createRate*10000))
            throw new InvalidDataException("Paid card creation rate requires a supported exact probability");
        var kinds=ParseDropKinds(clear);
        var profiles=ProbabilityProfiles(clear);
        if(profiles["default"][^1].Maximum<maximum||profiles.TryGetValue("event",out var paidRows)&&paidRows[^1].Maximum<maximum)
            throw new InvalidDataException("Paid card profiles do not cover the prepared PVF level domain");
        string[] typeTokens=Tokens(clear,"drop item type prob");
        if(typeTokens.Length!=4||typeTokens.Any(value=>!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("Paid card item types require four unsigned weights");
        var itemTypes=typeTokens.Select(value=>uint.Parse(value,NumberStyles.None,CultureInfo.InvariantCulture)).ToImmutableArray();
        ulong itemTypeWeight=0;foreach(uint weight in itemTypes)itemTypeWeight=checked(itemTypeWeight+weight);
        var itemBonuses=LocalDungeonClearRewardSource.ParseDifficultyDropBonuses(clear,isClient110);
        var special=ImmutableDictionary.CreateBuilder<string,string>(StringComparer.Ordinal);
        foreach(string tag in SpecialTags)
            special.Add(tag,isClient110&&!clear.Contains("["+tag+"]",StringComparison.OrdinalIgnoreCase)?string.Empty:LocalGameplayResourceText.Section(clear,tag));
        if(!isClient110)ValidateSpecialGroups(special["specific goldcard group"]);
        var rows=candidates.Take(MaximumCandidates+1).OrderBy(row=>row.Id).ToImmutableArray();
        if(rows.IsEmpty||rows.Length>MaximumCandidates||rows.Select(row=>row.Id).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Paid card compatibility candidate identities or count are invalid");
        int maxEquipLevel=isClient110?110:102;
        foreach(var row in rows)
            if(row.Id is 0 or uint.MaxValue||row.Grade is <1 or >255||row.MinimumLevel is <1 or >255||row.Rarity<0||row.Rarity>=rarityColumns
                ||row.Equipment&&(row.Grade>maxEquipLevel||row.MinimumLevel>maxEquipLevel||row.Recipe)
                ||row.Creature&&(!row.Equipment||row.Template is not null)
                ||row.Artifact is {} artifact&&(!row.Creature||!LocalSpecialAssetsRules.ValidTemplate(artifact)
                    ||artifact.Kind!=LocalSpecialItemKind.PetArtifact||artifact.TemplateId!=row.Id||artifact.ResourceHash!=row.DefinitionHash)
                ||!HashValid(row.DefinitionHash)||row.Template is {} template&&(!LocalItemRules.ValidTemplate(template)
                    ||template.TemplateId!=row.Id||row.Equipment==(template.Kind==LocalItemKind.Stackable)||template.MinimumLevel!=row.MinimumLevel
                    ||template.ResourceHash!=row.DefinitionHash))
                throw new InvalidDataException("Paid card candidate metadata or ordinary qualification is invalid");
        var pools=ImmutableDictionary.CreateBuilder<(byte,int),ImmutableArray<LocalDungeonDropCandidate>>();
        var creaturePools=ImmutableDictionary.CreateBuilder<(byte,int),ImmutableArray<LocalDungeonDropCandidate>>();
        var stackablePools=ImmutableDictionary.CreateBuilder<(byte,int),ImmutableArray<LocalDungeonDropCandidate>>();
        var recipePools=ImmutableDictionary.CreateBuilder<(byte,int),ImmutableArray<LocalDungeonDropCandidate>>();
        for(int level=1;level<=maximum;level++)
        {
            var window=windows[(byte)level];
            for(int r=0;r<rarityColumns;r++)
            {
                var pool=rows.Where(row=>row.CreationWeight>0&&row.Rarity==r&&row.Grade>=Math.Max(1,level-window.Down)
                    &&row.Grade<Math.Min(201,level+window.Up)).ToImmutableArray();
                pools[((byte)level,r)]=pool.Where(row=>row.Equipment).ToImmutableArray();
                creaturePools[((byte)level,r)]=pool.Where(row=>row.Creature).ToImmutableArray();
                stackablePools[((byte)level,r)]=pool.Where(row=>!row.Equipment).ToImmutableArray();
                recipePools[((byte)level,r)]=pool.Where(row=>!row.Equipment&&row.Recipe).ToImmutableArray();
            }
        }
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(string text)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(text);Span<byte> length=stackalloc byte[4];BinaryPrimitives.WriteInt32LittleEndian(length,bytes.Length);
            hash.AppendData(length);hash.AppendData(bytes);
        }
        Append(Policy);Append(Rules);Append(CommonPath);Append(commonHash.ToUpperInvariant());Append(common);
        Append(ClearPath);Append(clearHash.ToUpperInvariant());Append(clear);
        if(specificItems is not null)Append(specificItems.Hash);
        if(groups is not null)Append(groups.Hash);
        // Hash only the immutable source fields used by the paid-card plan.
        // Serializing the full PVF dungeon graph here walks optional cinematic
        // layers and can hit null metadata on the deployed .NET runtime during
        // startup.  The projection keeps the identity stable without making
        // startup depend on unrelated graph fields.
        foreach(var row in rows)Append(JsonSerializer.Serialize(new
        {
            row.Id,row.Grade,row.MinimumLevel,row.Rarity,row.CreationWeight,row.DefinitionHash,
            Template=row.Template is null?null:new {row.Template.TemplateId,row.Template.ResourceHash,row.Template.Kind,
                row.Template.MinimumLevel,row.Template.StackLimit,row.Template.MaximumDurability}
        }));
        foreach(var row in rows.Where(row=>!row.Equipment))
            Append("paid-stackable-card/v1;type1-all-stackables;type3-recipes;one-item;no-equipment-luck|"+JsonSerializer.Serialize(row));
        foreach(var row in rows.Where(row=>row.Creature))
            Append("paid-creature-card/v1;type2-and-type4;type4-no-equipment-luck;complete-special-claim|"+JsonSerializer.Serialize(row));
        foreach(var row in rows.Where(row=>row.Template?.InitialSealed==true||row.RequiresMagicSeal))
            Append(JsonSerializer.Serialize(new {Acquisition=row.Id,Sealed=row.Template?.InitialSealed==true,row.RequiresMagicSeal}));
        foreach(var definition in definitions)Append(JsonSerializer.Serialize(new
        {
            definition.Id,definition.MinimumLevel,definition.BasisLevel,definition.MazeIndex,definition.BossX,definition.BossY,
            definition.Difficulty,definition.SelectableDifficulties,definition.ChallengeStage,definition.ChallengeStages,
            StartX=definition.Start.X,StartY=definition.Start.Y,definition.ExperienceMultiplier,definition.ResourceHash,
            QuestConnections=definition.QuestConnections.Order().ToArray(),
            Rooms=LocalDungeonNavigation.OrderedRooms(definition).Select(room=>new
            {
                room.X,room.Y,room.MapId,room.Gates,MapAliases=room.MapAliases.Order().ToArray(),room.Monsters
            }).ToArray()
        }));
        string identity=Convert.ToHexString(hash.GetHashAndReset());
        if(equipmentGeneration is not null)identity=equipmentGeneration.BindInitialDurability(identity);
        return new(identity,costs.ToImmutable(),pools.ToImmutable(),
            rarity.Select(value=>(uint)value).ToImmutableArray(),checked((uint)(createRate*10000)),profiles,special.ToImmutable(),
            definitions.ToImmutableDictionary(row=>(row.Id,row.MazeIndex)),rows.Length,rows.Count(row=>row.Template is null&&row.Artifact is null))
            {CreatureCandidates=rows.Count(row=>row.Creature),CreaturePools=creaturePools.ToImmutable(),
                StackableCandidates=rows.Count(row=>!row.Equipment),StackablePools=stackablePools.ToImmutable(),RecipePools=recipePools.ToImmutable(),
                DropKinds=kinds,SpecificItems=specificItems,Groups=groups,
                KindHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("paid-drop-kind/v1|"+identity))),
                ItemTypes=itemTypes,ItemTypeWeight=itemTypeWeight,DifficultyItemBonuses=itemBonuses,EquipmentGeneration=equipmentGeneration};
    }

    private static ImmutableArray<uint> ParseDropKinds(string clear)
    {
        string[] values=Tokens(clear,"drop kind prob");
        // Preserve the existing synthetic/legacy random-only source when
        // this optional section is absent; a declared section needs both values.
        if(values.Length==0&&!clear.Contains("[drop kind prob]",StringComparison.Ordinal))return [];
        if(values.Length!=2||values.Any(value=>!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("Paid card kinds require two unsigned source values");
        return values.Select(value=>uint.Parse(value,NumberStyles.None,CultureInfo.InvariantCulture)).ToImmutableArray();
    }

    private static ImmutableDictionary<string,ImmutableArray<LocalDungeonPaidCardProbabilityRow>> ProbabilityProfiles(string clear)
    {
        string[] counts=Tokens(clear,"drop prob count");
        if(counts.Length!=1)throw new InvalidDataException("Paid card probability row count is absent");
        int count=Integer(counts[0],1,64);string body=LocalGameplayResourceText.Section(clear,"drop prob");
        var profiles=ImmutableDictionary.CreateBuilder<string,ImmutableArray<LocalDungeonPaidCardProbabilityRow>>(StringComparer.Ordinal);
        int consumed=0;
        foreach(Match match in Regex.Matches(body,@"\G\s*`([^`]+)`\s*([^`]*)(?=`|$)"))
        {
            string name=match.Groups[1].Value;string[] values=match.Groups[2].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(name.Length is 0 or >128||values.Length!=count*4)throw new InvalidDataException("Paid card profile rows are incomplete");
            var rows=ImmutableArray.CreateBuilder<LocalDungeonPaidCardProbabilityRow>();int expected=1;
            for(int at=0;at<values.Length;at+=4)
            {
                byte first=Level(values[at]),last=Level(values[at+1]);
                if(first!=expected||last<first)throw new InvalidDataException("Paid card probability ranges overlap or leave a gap");
                rows.Add(new(first,last,(uint)Integer(values[at+2],0,10000),(uint)Integer(values[at+3],0,ushort.MaxValue)));expected=last+1;
            }
            if(expected<=100||!profiles.TryAdd(name,rows.ToImmutable()))throw new InvalidDataException("Paid card profile is repeated or lacks level1..100");
            consumed=match.Index+match.Length;
        }
        if(profiles.Count is 0 or >32||!profiles.ContainsKey("default")||!string.IsNullOrWhiteSpace(body[consumed..]))
            throw new InvalidDataException("Paid card probability profile grammar is unsupported");
        return profiles.ToImmutable();
    }
    private static void ValidateSpecialGroups(string body)
    {
        var seen=new HashSet<int>();
        foreach(string group in LocalGameplayResourceText.Blocks(body,"reward group"))
        {
            int end=group.IndexOf('[');string[] heading=group[..(end<0?group.Length:end)].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(heading.Length!=1||!seen.Add(Integer(heading[0],1,ushort.MaxValue)))throw new InvalidDataException("Paid card special group identity is invalid");
            var types=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(group,"reward dungeon type list"));
            var items=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(group,"reward item list"));
            if(types.IsEmpty||types.Any(type=>type is <0 or >ushort.MaxValue)||items.IsEmpty||items.Length%3!=0||items.Any(value=>value<=0))
                throw new InvalidDataException("Paid card special group declarations are malformed");
        }
    }
    private static void RequireConventionalType(string script)
    {
        string type=LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(script,"equipment type"));
        // An optional numeric equipment-type parameter is part of the PVF grammar.
        var match=Regex.Match(type,@"^([^\]]+)\]`(?:\s+\d+)?$");if(match.Success)type=match.Groups[1].Value;
        if(type is not ("weapon" or "coat" or "shoulder" or "pants" or "waist" or "shoes" or "amulet" or "wrist" or "ring" or "support" or "magic stone" or "earring"))
            throw new InvalidDataException("Paid card compatibility equipment left its conventional type scope");
    }
    private static ImmutableArray<LocalDungeonDefinition> Definitions(IEnumerable<LocalDungeonDefinition> definitions)
    {
        var rows=definitions.Take(MaximumDefinitions+1).OrderBy(row=>row.Id).ThenBy(row=>row.MazeIndex).ToImmutableArray();
        if(rows.IsEmpty||rows.Length>MaximumDefinitions||rows.Select(row=>(row.Id,row.MazeIndex)).Distinct().Count()!=rows.Length
            ||rows.Any(row=>row.Id==0||!HashValid(row.ResourceHash)))
            throw new InvalidDataException("Paid card prepared definition identities or count are invalid");
        return rows;
    }
    private static readonly string[] SpecialTags=["specific goldcard group","dungeon_index specific reward rate",
        "dungeon index privilege service reward rate","special dungeon clear reward","static table","clear reward gold",
        "special clear reward item","cardslot specific reward table","gold card blank item","pcroom card blank item","item drop rarity control"];
    private static string[] Tokens(string text,string tag)=>LocalGameplayResourceText.Section(text,tag).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static void Rows(int length,int columns)
    {if(length==0||length>255*columns||length%columns!=0)throw new InvalidDataException("Paid card table requires complete bounded rows");}
    private static byte Level(string value)=>checked((byte)Integer(value,1,255));
    private static uint Positive(string value)=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint result)&&result>0
        ?result:throw new InvalidDataException("Paid card positive amount is invalid");
    private static int Integer(string value,int minimum,int maximum)=>int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int result)&&result>=minimum&&result<=maximum
        ?result:throw new InvalidDataException("Paid card integer is outside its supported range");
    private static int SignedInteger(string value,int minimum,int maximum)=>int.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int result)&&result>=minimum&&result<=maximum
        ?result:throw new InvalidDataException("Paid card integer is outside its supported range");
    private static bool HashValid(string hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
    private sealed class StableDraw
    {
        private readonly byte[] _seed;private uint _counter;
        public StableDraw(LocalDungeonState run,uint weightedKills,string hash)
        {
            Span<byte> input=stackalloc byte[57];run.RunId.TryWriteBytes(input[..16]);BinaryPrimitives.WriteUInt32LittleEndian(input[16..],run.Seed);
            input[20]=run.RewardLevel;BinaryPrimitives.WriteUInt32LittleEndian(input[21..],weightedKills);Convert.FromHexString(hash).CopyTo(input[25..]);
            _seed=SHA256.HashData(input);
        }
        public ulong Next(ulong upper)
        {
            if(upper==0)throw new InvalidDataException("Paid card sampling range is empty");
            ulong threshold=unchecked(0UL-upper)%upper;Span<byte> input=stackalloc byte[36];_seed.CopyTo(input);
            for(int attempt=0;attempt<16;attempt++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(input[32..],_counter++);ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
                if(sample>=threshold)return sample%upper;
            }
            throw new InvalidDataException("Paid card sampling exhausted its bounded rejection attempts");
        }
    }
}
