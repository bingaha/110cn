using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Read-only projection of <c>etc/itemdropinfo_clearreward.etc</c>.
///
/// This resource is the native clear-reward source, separate from ordinary
/// monster drops and from the card settlement owners.  The projection keeps
/// the source scales and rows intact; it deliberately exposes no server-side
/// roll or grant method until the native clear trigger and packet sequence are
/// confirmed.
/// </summary>
public sealed class LocalDungeonClearRewardSource
{
    public const string ResourcePath="etc/itemdropinfo_clearreward.etc";
    private const int Budget=1024*1024;

    public sealed record ProbabilityRange(byte MinimumLevel,byte MaximumLevel,uint Probability,uint Auxiliary);
    public sealed record ProbabilityProfile(string Name,ImmutableArray<ProbabilityRange> Ranges);
    public sealed record PartyBonus(int DungeonType,ImmutableArray<decimal> Multipliers);
    public sealed record MapCountRate(uint MaximumCount,uint Rate);
    // These rows are part of the native clear-reward resource, but they are
    // not interchangeable with the ordinary default card profile. Keep the
    // complete tuple so a later owner can select them only after its native
    // trigger and dungeon-type mapping are proven.
    public sealed record RewardItem(uint Item,uint Weight,uint Quantity);
    public sealed record SpecificGoldcardGroup(uint Group,ImmutableArray<uint> DungeonTypes,
        ImmutableArray<RewardItem> Items);
    public sealed record DungeonIndexRewardRate(uint DungeonType,uint DungeonIndex,uint Variant,
        ImmutableArray<RewardItem> Items);
    // These two sections are native resource records, not server-side grant
    // instructions.  Keep their owner/index shape intact so a future native
    // trigger can select them without treating legacy mail rewards as current
    // farming rewards.
    public sealed record PrivilegeServiceRewardRate(uint DungeonIndex,uint Variant,
        RewardItem Item);
    public sealed record SpecialClearRewardItemList(uint Maximum,uint DrawCount,
        ImmutableArray<(uint Item,uint Weight)> Items);
    public sealed record SpecialDungeonClearEntry(uint DungeonIndex,
        ImmutableArray<RewardItem> ClearRewards,ImmutableArray<RewardItem> SpecialRewards,
        SpecialClearRewardItemList ItemList);
    public sealed record SpecialDungeonClearReward(uint DungeonType,
        ImmutableArray<string> MailMessages,ImmutableArray<SpecialDungeonClearEntry> Entries)
    {
        public ImmutableArray<uint> DungeonIndexes=>Entries.Select(entry=>entry.DungeonIndex).ToImmutableArray();
    }
    public sealed record ClearRewardGoldRate(uint DungeonIndex,uint Rate);
    public sealed record SpecialClearRewardItemGroup(ImmutableArray<uint> DungeonIndexes,
        ImmutableArray<SpecialClearRewardItem> Items);
    public sealed record SpecialClearRewardItem(uint Item,uint Variant,uint Weight,uint Quantity);
    public sealed record CardSlotReward(string Slot,uint Item,uint Weight,uint Quantity);
    public sealed record CardSlotRewardTable(string Name,ImmutableArray<CardSlotReward> Rewards);
    // The blank-card sections use a compact native triple (weight, item,
    // quantity).  Preserve the source order and scale; these rows are not
    // ordinary card-slot rewards and are intentionally not rolled here until
    // the native card-type trigger is identified.
    public sealed record BlankCardItem(uint Weight,uint Item,uint Quantity);
    // These declarations are part of the same native clear-reward resource,
    // but their owner and packet trigger are not proven by the current server
    // protocol.  Keep the exact section body in the immutable snapshot instead
    // of silently dropping it.  Consumers must still prove the native trigger
    // before turning any row into an award.
    public sealed record NativeSection(string Name,string Body);
    public sealed record Snapshot(string Hash,ImmutableArray<ProbabilityProfile> Profiles,
        ImmutableArray<uint> DropKindProbabilities,ImmutableArray<uint> DropItemTypeProbabilities,
        ImmutableArray<decimal> DifficultyDropBonuses,ImmutableArray<uint> RarityThresholds,
        ImmutableArray<PartyBonus> PartyBonuses,ImmutableArray<decimal> GoldDropBonuses,
        ImmutableArray<MapCountRate> MapCountRates,ImmutableArray<SpecificGoldcardGroup> SpecificGoldcardGroups,
        ImmutableArray<DungeonIndexRewardRate> DungeonIndexRewardRates,
        ImmutableArray<PrivilegeServiceRewardRate> PrivilegeServiceRewardRates,
        ImmutableArray<SpecialDungeonClearReward> SpecialDungeonClearRewards)
    {
        public ImmutableArray<NativeSection> AdditionalNativeSections {get;init;}=[];
        public int RarityColumns {get;init;}=8;
        public ImmutableArray<ClearRewardGoldRate> ClearRewardGoldRates {get;init;}=[];
        public ImmutableArray<SpecialClearRewardItemGroup> SpecialClearRewardItemGroups {get;init;}=[];
        public ImmutableArray<CardSlotRewardTable> CardSlotRewardTables {get;init;}=[];
        public ImmutableArray<BlankCardItem> GoldCardBlankItems {get;init;}=[];
        public ImmutableArray<BlankCardItem> PcroomCardBlankItems {get;init;}=[];
    }

    private readonly Snapshot _snapshot;
    private LocalDungeonClearRewardSource(Snapshot snapshot)=>_snapshot=snapshot;
    public Snapshot Native=>_snapshot;
    public string Hash=>_snapshot.Hash;
    public ImmutableArray<ProbabilityProfile> Profiles=>_snapshot.Profiles;

    public static LocalDungeonClearRewardSource Prepare(PvfResourceProvider resources)
    {
        int budget=resources.BudgetPolicy.IsClient110?resources.BudgetPolicy.MaxScriptBytes:Budget;
        string text=resources.ReadText(ResourcePath,budget);
        return Parse(text,resources.Probe(ResourcePath).Sha256,allowZeroTail:false,isClient110:resources.BudgetPolicy.IsClient110);
    }

    public static LocalDungeonClearRewardSource Parse(string text,string sourceHash,bool allowZeroTail=false)
        =>Parse(text,sourceHash,allowZeroTail,isClient110:false);

    internal static LocalDungeonClearRewardSource Parse(string text,string sourceHash,bool allowZeroTail,bool isClient110)
    {
        int maxLen=isClient110?ResourceBudgetPolicy.Client110MaxScriptBytes:Budget;
        if(text.Length>maxLen||!ValidHash(sourceHash))
            throw new InvalidDataException("PVF clear-reward source exceeds the preparation bound or lacks its byte hash");
        int rangeCount=PositiveInt(SectionTokens(text,"drop prob count"),"drop prob count",64);
        var profiles=ParseProfiles(Section(text,"drop prob"),rangeCount);
        var kind=Unsigned(SectionTokens(text,"drop kind prob"),"drop kind prob",64);
        var itemType=Unsigned(SectionTokens(text,"drop item type prob"),"drop item type prob",64);
        var difficulty=Decimals(SectionTokens(text,"dungeon difficulty drop bonusrate"),"dungeon difficulty drop bonusrate",5,allowExtra:isClient110);
        var rarity=Unsigned(SectionTokens(text,"basis of rarity dicision"),"basis of rarity dicision",9);
        if(rarity.Length is not (8 or 9)||rarity.Any(value=>(uint)value>1_000_000+(uint)rarity.Length-4)||(!allowZeroTail&&!rarity.SequenceEqual(rarity.Order()))
            ||allowZeroTail&&!OrderedWithZeroTail(rarity))
            throw new InvalidDataException("PVF clear-reward rarity thresholds are not ordered: "+string.Join(' ',rarity));
        var party=ParsePartyBonuses(Section(text,"party member drop bonusrate"));
        var goldSection=Section(text,"dungeon difficulty gold drop bonusrate");
        var gold=isClient110&&goldSection.Contains("[dungeon type]",StringComparison.OrdinalIgnoreCase)
            ?ParseTypedGoldDropBonuses(goldSection)
            :Decimals(Tokens(goldSection),"dungeon difficulty gold drop bonusrate",5,allowExtra:isClient110);
        var counts=Unsigned(SectionTokens(text,"reward item rate per map max count"),"reward item rate per map max count",64);
        if(counts.Length==0||counts.Length%2!=0)
            throw new InvalidDataException("PVF clear-reward map count table is incomplete");
        var map=ImmutableArray.CreateBuilder<MapCountRate>(counts.Length/2);
        for(int at=0;at<counts.Length;at+=2)
        {
            if(counts[at]==0||counts[at+1]==0)throw new InvalidDataException("PVF clear-reward map count row is not positive");
            map.Add(new(counts[at],counts[at+1]));
        }
        var specific=ParseSpecificGoldcardGroups(OptionalSection(text,"specific goldcard group"));
        var indexed=ParseDungeonIndexRewardRates(OptionalSection(text,"dungeon_index specific reward rate"));
        var privilege=ParsePrivilegeServiceRewardRates(OptionalSection(text,"dungeon index privilege service reward rate"));
        var special=ParseSpecialDungeonClearRewards(OptionalSection(text,"special dungeon clear reward"));
        var additional=ParseAdditionalNativeSections(text);
        var clearGold=ParseClearRewardGoldRates(OptionalSection(text,"clear reward gold"));
        var specialItems=ParseSpecialClearRewardItemGroups(OptionalSection(text,"special clear reward item"));
        var cardSlots=ParseCardSlotRewardTables(OptionalSection(text,"cardslot specific reward table"));
        var goldCardBlank=ParseBlankCardItems(OptionalSection(text,"gold card blank item"),"gold card blank item");
        var pcroomCardBlank=ParseBlankCardItems(OptionalSection(text,"pcroom card blank item"),"pcroom card blank item");
        string identity=ResourcePath+"|"+sourceHash.ToUpperInvariant()+"\n"+text;
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return new(new(hash,profiles,kind,itemType,difficulty,rarity,party,gold,map.ToImmutable(),specific,indexed,privilege,special)
        {
            RarityColumns=rarity.Length,
            AdditionalNativeSections=additional,
            ClearRewardGoldRates=clearGold,
            SpecialClearRewardItemGroups=specialItems,
            CardSlotRewardTables=cardSlots,
            GoldCardBlankItems=goldCardBlank,
            PcroomCardBlankItems=pcroomCardBlank
        });
    }

    private static ImmutableArray<ProbabilityProfile> ParseProfiles(string body,int rangeCount)
    {
        var result=ImmutableArray.CreateBuilder<ProbabilityProfile>();int consumed=0;
        foreach(Match match in Regex.Matches(body,@"\G\s*`(?<name>[^`]*)`\s*(?<values>[^`]*)(?=`|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            string name=match.Groups["name"].Value;
            if(name.Length==0||!result.All(row=>row.Name!=name))throw new InvalidDataException("PVF clear-reward profile is repeated or unnamed");
            var values=Unsigned(match.Groups["values"].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries),"drop prob",rangeCount*4);
            var rows=ImmutableArray.CreateBuilder<ProbabilityRange>(rangeCount);int next=1;
            for(int at=0;at<values.Length;at+=4)
            {
                if(values[at]!=next||values[at+1]<values[at]||values[at+1]>byte.MaxValue||values[at+2]>10000)
                    throw new InvalidDataException("PVF clear-reward profile range is not contiguous or uses an invalid probability");
                rows.Add(new((byte)values[at],(byte)values[at+1],values[at+2],values[at+3]));
                next=checked((int)values[at+1]+1);
            }
            result.Add(new(name,rows.ToImmutable()));consumed=match.Index+match.Length;
        }
        if(result.Count==0||!string.IsNullOrWhiteSpace(body[consumed..]))
            throw new InvalidDataException("PVF clear-reward profile table is incomplete or has unsupported syntax");
        return result.ToImmutable();
    }

    private static ImmutableArray<PartyBonus> ParsePartyBonuses(string body)
    {
        var result=ImmutableArray.CreateBuilder<PartyBonus>();int consumed=0;
        foreach(Match match in Regex.Matches(body,@"(?ms)^\[dungeon type\]\s*(?<values>.*?)^\[/dungeon type\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            string[] tokens=Tokens(match.Groups["values"].Value);if(tokens.Length!=5)throw new InvalidDataException("PVF clear-reward party bonus row is incomplete");
            if(!int.TryParse(tokens[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int dungeonType))throw new InvalidDataException("PVF clear-reward party dungeon type is invalid");
            var values=Decimals(tokens[1..],"party member drop bonusrate",4);result.Add(new(dungeonType,values));consumed=match.Index+match.Length;
        }
        if(result.Count==0||!string.IsNullOrWhiteSpace(body[consumed..]))throw new InvalidDataException("PVF clear-reward party bonus table is incomplete");
        return result.ToImmutable();
    }

    internal static ImmutableArray<SpecificGoldcardGroup> ParseSpecificGoldcardGroups(string body)
    {
        if(string.IsNullOrWhiteSpace(body))return [];
        var result=ImmutableArray.CreateBuilder<SpecificGoldcardGroup>();var seen=new HashSet<uint>();
        foreach(string group in LocalGameplayResourceText.Blocks(body,"reward group"))
        {
            int first=group.IndexOf('[');
            string header=(first<0?group:group[..first]).Trim();
            string[] headerTokens=Tokens(header);
            if(headerTokens.Length!=1||!uint.TryParse(headerTokens[0],NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                ||id==0||!seen.Add(id))throw new InvalidDataException("PVF clear-reward goldcard group identity is invalid");
            var types=Unsigned(SectionTokens(group,"reward dungeon type list"),"reward dungeon type list",256);
            var values=Unsigned(SectionTokens(group,"reward item list"),"reward item list",768);
            if(types.IsEmpty||values.IsEmpty||values.Length%3!=0)
                throw new InvalidDataException("PVF clear-reward goldcard group is incomplete");
            var items=ImmutableArray.CreateBuilder<RewardItem>(values.Length/3);
            for(int at=0;at<values.Length;at+=3)
            {
                if(values[at]==0||values[at+1]==0||values[at+2]==0)
                    throw new InvalidDataException("PVF clear-reward goldcard item is invalid");
                items.Add(new(values[at],values[at+1],values[at+2]));
            }
            result.Add(new(id,types,items.ToImmutable()));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<DungeonIndexRewardRate> ParseDungeonIndexRewardRates(string body)
    {
        if(string.IsNullOrWhiteSpace(body))return [];
        var result=ImmutableArray.CreateBuilder<DungeonIndexRewardRate>();
        foreach(string block in LocalGameplayResourceText.Blocks(body,"dungeon type"))
        {
            var values=LocalGameplayResourceText.Integers(block).ToArray();
            if(values.Length<6||(values.Length-1)%5!=0||values[0]<=0)
                throw new InvalidDataException("PVF clear-reward dungeon-index row is malformed");
            // The five-field tuples are (dungeon index, variant, item, weight,
            // quantity). Keep one immutable record per tuple to avoid claiming
            // that different indices share a selection pool.
            for(int at=1;at<values.Length;at+=5)
            {
                if(values[at]<=0||values[at+1]<0||values[at+2]<=0||values[at+3]<=0||values[at+4]<=0)
                    throw new InvalidDataException("PVF clear-reward dungeon-index item is invalid");
                result.Add(new(checked((uint)values[0]),checked((uint)values[at]),checked((uint)values[at+1]),
                    [new(checked((uint)values[at+2]),checked((uint)values[at+3]),checked((uint)values[at+4]))]));
            }
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<PrivilegeServiceRewardRate> ParsePrivilegeServiceRewardRates(string body)
    {
        if(string.IsNullOrWhiteSpace(body))return [];
        var result=ImmutableArray.CreateBuilder<PrivilegeServiceRewardRate>();
        var seen=new HashSet<(uint DungeonIndex,uint Variant)>();
        foreach(string block in LocalGameplayResourceText.Blocks(body,"dungeon type"))
        {
            var values=LocalGameplayResourceText.Integers(block).ToArray();
            if(values.Length!=5||values[0]<=0||values[1]<0||values[2]<=0||values[3]<=0||values[4]<=0)
                throw new InvalidDataException("PVF clear-reward privilege-service row is malformed");
            var key=(checked((uint)values[0]),checked((uint)values[1]));
            if(!seen.Add(key))throw new InvalidDataException("PVF clear-reward privilege-service row is repeated");
            result.Add(new(key.Item1,key.Item2,new(checked((uint)values[2]),checked((uint)values[3]),checked((uint)values[4]))));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<SpecialDungeonClearReward> ParseSpecialDungeonClearRewards(string body)
    {
        if(string.IsNullOrWhiteSpace(body))return [];
        var result=ImmutableArray.CreateBuilder<SpecialDungeonClearReward>();
        var seen=new HashSet<uint>();
        foreach(string block in LocalGameplayResourceText.Blocks(body,"dungeon type"))
        {
            var typeValues=LocalGameplayResourceText.Integers(block.Split('[',2)[0]);
            if(typeValues.Length!=1||typeValues[0]<=0)
                throw new InvalidDataException("PVF clear-reward special dungeon type is malformed");
            uint dungeonType=checked((uint)typeValues[0]);
            if(!seen.Add(dungeonType))throw new InvalidDataException("PVF clear-reward special dungeon type is repeated");
            string mail=LocalGameplayResourceText.Section(block,"mail message");
            var mailTokens=Regex.Matches(mail,@"`(?<value>[^`]*)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
                .Select(match=>match.Groups["value"].Value).ToImmutableArray();
            if(mailTokens.Length==0||mailTokens.Any(value=>value.Length==0))
                throw new InvalidDataException("PVF clear-reward special mail message is malformed");
            var entries=ImmutableArray.CreateBuilder<SpecialDungeonClearEntry>();
            var seenIndexes=new HashSet<uint>();
            foreach(string indexBlock in LocalGameplayResourceText.Blocks(block,"dungeon index"))
            {
                var indexes=Unsigned(Tokens(indexBlock.Split('[',2)[0]),"dungeon index",1);
                uint dungeonIndex=indexes[0];
                if(!seenIndexes.Add(dungeonIndex))throw new InvalidDataException("PVF clear-reward dungeon index is repeated");
                var clear=RewardItems(SectionTokens(indexBlock,"clear reward"),"clear reward");
                var special=RewardItems(SectionTokens(indexBlock,"special clear reward"),"special clear reward");
                var list=SpecialItemList(SectionTokens(indexBlock,"special clear reward item list"));
                entries.Add(new(dungeonIndex,clear,special,list));
            }
            if(entries.Count==0)throw new InvalidDataException("PVF clear-reward special dungeon has no index");
            result.Add(new(dungeonType,mailTokens,entries.ToImmutable()));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<NativeSection> ParseAdditionalNativeSections(string text)
    {
        var result=ImmutableArray.CreateBuilder<NativeSection>();
        foreach(string tag in AdditionalSectionTags)
        {
            string body=OptionalSection(text,tag);
            if(body.Length!=0||Regex.IsMatch(text,"(?m)^\\["+Regex.Escape(tag)+"\\]",RegexOptions.CultureInvariant))
                result.Add(new(tag,body));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<ClearRewardGoldRate> ParseClearRewardGoldRates(string body)
    {
        if(string.IsNullOrWhiteSpace(body))return [];
        var values=Unsigned(Tokens(body),"clear reward gold",512);
        if(values.Length==0||values.Length%2!=0)throw new InvalidDataException("PVF clear-reward gold rows are incomplete");
        var result=ImmutableArray.CreateBuilder<ClearRewardGoldRate>(values.Length/2);var seen=new HashSet<uint>();
        for(int at=0;at<values.Length;at+=2)
        {
            if(values[at]==0||values[at+1]>1000000||!seen.Add(values[at]))
                throw new InvalidDataException("PVF clear-reward gold row is invalid or repeated");
            result.Add(new(values[at],values[at+1]));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<SpecialClearRewardItemGroup> ParseSpecialClearRewardItemGroups(string body)
    {
        if(string.IsNullOrWhiteSpace(body))return [];
        var result=ImmutableArray.CreateBuilder<SpecialClearRewardItemGroup>();
        foreach(string group in LocalGameplayResourceText.Blocks(body,"group"))
        {
            var indexes=Unsigned(Tokens(LocalGameplayResourceText.Section(group,"dungeon")),"special clear reward dungeon",256);
            if(indexes.IsEmpty||indexes.Any(value=>value==0)||indexes.Distinct().Count()!=indexes.Length)
                throw new InvalidDataException("PVF special clear-reward group dungeon list is invalid");
            var values=Unsigned(SectionTokens(group,"reward item"),"special clear reward item",1024);
            if(values.Length==0||values.Length%4!=0)
                throw new InvalidDataException("PVF special clear-reward item rows are incomplete");
            var items=ImmutableArray.CreateBuilder<SpecialClearRewardItem>(values.Length/4);
            for(int at=0;at<values.Length;at+=4)
            {
                if(values[at]==0||values[at+2]==0||values[at+3]==0)
                    throw new InvalidDataException("PVF special clear-reward item row is invalid");
                items.Add(new(values[at],values[at+1],values[at+2],values[at+3]));
            }
            result.Add(new(indexes,items.ToImmutable()));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<CardSlotRewardTable> ParseCardSlotRewardTables(string body)
    {
        if(string.IsNullOrWhiteSpace(body))return [];
        var result=ImmutableArray.CreateBuilder<CardSlotRewardTable>();var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(string table in LocalGameplayResourceText.Blocks(body,"table"))
        {
            Match header=Regex.Match(table,@"^\s*`(?<name>[^`]+)`(?<rows>[\s\S]*)$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!header.Success||!names.Add(header.Groups["name"].Value))
                throw new InvalidDataException("PVF cardslot reward table name is invalid or repeated");
            string rows=header.Groups["rows"].Value;var rewards=ImmutableArray.CreateBuilder<CardSlotReward>();int consumed=0;
            foreach(Match row in Regex.Matches(rows,@"\s*`(?<slot>[^`]+)`\s+(?<item>\d+)\s+(?<weight>\d+)\s+(?<quantity>\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            {
                if(row.Index!=consumed||!uint.TryParse(row.Groups["item"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint item)
                    ||!uint.TryParse(row.Groups["weight"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint weight)
                    ||!uint.TryParse(row.Groups["quantity"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint quantity)
                    ||weight==0||quantity==0)
                    throw new InvalidDataException("PVF cardslot reward row is malformed");
                rewards.Add(new(row.Groups["slot"].Value,item,weight,quantity));consumed=row.Index+row.Length;
            }
            if(rewards.Count==0||!string.IsNullOrWhiteSpace(rows[consumed..]))
                throw new InvalidDataException("PVF cardslot reward table is incomplete");
            result.Add(new(header.Groups["name"].Value,rewards.ToImmutable()));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<BlankCardItem> ParseBlankCardItems(string body,string tag)
    {
        if(string.IsNullOrWhiteSpace(body))return [];
        var values=Unsigned(Tokens(body),tag,768);
        if(values.Length==0||values.Length%3!=0)
            throw new InvalidDataException("PVF clear-reward "+tag+" rows are incomplete");
        var result=ImmutableArray.CreateBuilder<BlankCardItem>(values.Length/3);
        for(int at=0;at<values.Length;at+=3)
        {
            if(values[at]==0||values[at+1]==0||values[at+2]==0)
                throw new InvalidDataException("PVF clear-reward "+tag+" row is invalid");
            result.Add(new(values[at],values[at+1],values[at+2]));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<RewardItem> RewardItems(string[] values,string tag)
    {
        if(values.Length==0||values.Length%3!=0)
            throw new InvalidDataException("PVF clear-reward "+tag+" row is incomplete");
        var result=ImmutableArray.CreateBuilder<RewardItem>(values.Length/3);
        for(int at=0;at<values.Length;at+=3)
        {
            if(!uint.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint item)
                ||!uint.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint weight)
                ||!uint.TryParse(values[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out uint quantity)
                ||item==0||weight==0||quantity==0)
                throw new InvalidDataException("PVF clear-reward "+tag+" item is invalid");
            result.Add(new(item,weight,quantity));
        }
        return result.ToImmutable();
    }

    private static SpecialClearRewardItemList SpecialItemList(string[] values)
    {
        if(values.Length<4||(values.Length-2)%2!=0
            ||!uint.TryParse(values[0],NumberStyles.None,CultureInfo.InvariantCulture,out uint maximum)
            ||!uint.TryParse(values[1],NumberStyles.None,CultureInfo.InvariantCulture,out uint drawCount)
            ||maximum==0||drawCount==0)
            throw new InvalidDataException("PVF clear-reward special item list is incomplete");
        var items=ImmutableArray.CreateBuilder<(uint Item,uint Weight)>((values.Length-2)/2);
        for(int at=2;at<values.Length;at+=2)
        {
            if(!uint.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint item)
                ||!uint.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint weight)
                ||item==0||weight==0)
                throw new InvalidDataException("PVF clear-reward special item list entry is invalid");
            items.Add((item,weight));
        }
        return new(maximum,drawCount,items.ToImmutable());
    }

    private static string Section(string text,string tag)=>LocalGameplayResourceText.Section(text,tag);
    private static readonly string[] AdditionalSectionTags=
    [
        "gold card blank item",
        "pcroom card blank item",
        "chronicle set reward rate",
        "static table",
        "clear reward gold",
        "special clear reward item",
        "cardslot specific reward table"
    ];
    private static string OptionalSection(string text,string tag)
        =>Regex.IsMatch(text,"(?m)^\\["+Regex.Escape(tag)+"\\]",RegexOptions.CultureInvariant)
            ?Section(text,tag):string.Empty;
    private static string[] SectionTokens(string text,string tag)=>Tokens(Section(text,tag));
    private static string[] Tokens(string value)=>value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static int PositiveInt(string[] values,string tag,int maximum)
        =>values.Length==1&&int.TryParse(values[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int number)&&number>0&&number<=maximum
            ?number:throw new InvalidDataException("PVF clear-reward "+tag+" is invalid");
    private static ImmutableArray<uint> Unsigned(string[] values,string tag,int expectedMaximum)
    {
        if(values.Length==0||values.Length>expectedMaximum||values.Any(value=>!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("PVF clear-reward "+tag+" is invalid");
        return values.Select(value=>uint.Parse(value,NumberStyles.None,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    internal static ImmutableArray<decimal> ParseDifficultyDropBonuses(string text,bool isClient110=false)
    {
        var values=Decimals(SectionTokens(text,"dungeon difficulty drop bonusrate"),"dungeon difficulty drop bonusrate",5,allowExtra:isClient110);
        return values.Length>5?values.Take(5).ToImmutableArray():values;
    }

    internal static ImmutableArray<decimal> ParseTypedGoldDropBonuses(string section)
    {
        foreach(string block in LocalGameplayResourceText.Blocks(section,"dungeon type"))
        {
            var tokens=Tokens(block);
            if(tokens.Length>=6&&int.TryParse(tokens[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int dungeonType)&&dungeonType==-1)
                return Decimals(tokens[1..6],"dungeon difficulty gold drop bonusrate",5);
        }
        foreach(string block in LocalGameplayResourceText.Blocks(section,"dungeon type"))
        {
            var tokens=Tokens(block);
            if(tokens.Length>=6)
                return Decimals(tokens[1..6],"dungeon difficulty gold drop bonusrate",5);
        }
        throw new InvalidDataException("PVF clear-reward dungeon difficulty gold drop bonusrate is invalid");
    }

    private static ImmutableArray<decimal> Decimals(string[] values,string tag,int expected,bool allowExtra=false)
    {
        if((allowExtra?values.Length<expected:values.Length!=expected)||values.Any(value=>!decimal.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out decimal number)||number<0))
            throw new InvalidDataException("PVF clear-reward "+tag+" is invalid");
        return values.Select(value=>decimal.Parse(value,NumberStyles.Float,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static bool ValidHash(string hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
    private static bool OrderedWithZeroTail(ImmutableArray<uint> values)
    {
        var prefix=values.TakeWhile(value=>value!=0).ToArray();
        return values.Skip(prefix.Length).All(value=>value==0)
            &&prefix.SequenceEqual(prefix.Order());
    }
}
