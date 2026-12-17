using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen PVF ordinary-equipment generation weights, not an independent-drop chance.</summary>
public sealed class LocalDungeonEquipmentGenerationParameters
{
    public const string Policy="PVFOrdinaryEquipmentUpgrade/v4;initial-durability-reference;older-five-quality-seeds-and-main-monster-object-callers;first-weight-f32-gap-factor;inclusive-weighted-reference;no-extra-hell-or-card-upgrade";
    // Older generateEquipGrade returns representative opaque seeds, not
    // quality percentages or rarity IDs. Matching N9 classifier03AC4720 maps
    // these seeds to bins0..4; server weighting and RNG remain reference-based.
    private static readonly ImmutableArray<uint> QualitySeeds=[0x5aa7,0xfa6,0x6a23,0x5df0,0x7270];
    public sealed record UpgradeWeight(byte Level,int Weight);
    public sealed record GapRate(int Gap,float Factor);
    public string Hash {get;}
    public byte? DamagedEquipmentRatio {get;}
    public string InitialDurabilityHash {get;}
    public ImmutableDictionary<int,ImmutableArray<UpgradeWeight>> Rarities {get;}
    public ImmutableArray<GapRate> Rates {get;}
    private LocalDungeonEquipmentGenerationParameters(string hash,
        ImmutableDictionary<int,ImmutableArray<UpgradeWeight>> rarities,ImmutableArray<GapRate> rates,byte? damagedRatio)
    {
        Hash=hash;Rarities=rarities;Rates=rates;DamagedEquipmentRatio=damagedRatio;
        InitialDurabilityHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash+"\ninitial-durability-v1")));
    }

    public static LocalDungeonEquipmentGenerationParameters Prepare(PvfResourceProvider resources)
        =>Parse(resources.ReadText(LocalDungeonLuckParameters.Path,1024*1024),resources.Probe(LocalDungeonLuckParameters.Path).Sha256);

    public static LocalDungeonEquipmentGenerationParameters Parse(string text,string sourceHash)
    {
        if(text.Length>1024*1024||sourceHash.Length!=64||!sourceHash.All(Uri.IsHexDigit))throw Invalid("source identity");
        string damagedBody=LocalGameplayResourceText.Section(text,"damaged equipment ratio");
        byte? damagedRatio=null;
        if(!string.IsNullOrWhiteSpace(damagedBody))
        {
            if(!byte.TryParse(damagedBody.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out byte ratio)||ratio>100)
                throw Invalid("unsupported initial durability percentage");
            damagedRatio=ratio;
        }
        else if(Regex.IsMatch(text,@"(?m)^\s*\[damaged equipment ratio\]\s*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            throw Invalid("empty initial durability percentage");
        string body=LocalGameplayResourceText.Section(text,"drop upgrade rarity");
        string rateBody=LocalGameplayResourceText.Section(text,"drop bonus of dungeon level increase");
        var lexemes=Regex.Matches(body,@"`[^`]*`|[^\s`]+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=0;
        foreach(Match token in lexemes)
        {
            if(!string.IsNullOrWhiteSpace(body[consumed..token.Index]))throw Invalid("rarity token");
            consumed=token.Index+token.Length;
        }
        if(!string.IsNullOrWhiteSpace(body[consumed..]))throw Invalid("rarity tail");
        var tokens=lexemes.Select(m=>m.Value).ToArray();
        if(tokens.Length>4096)throw Invalid("rarity size");
        string[] labels=["common","uncommon","rare","unique","epic","chronicle","legendary","mythology"];
        var rarities=ImmutableDictionary.CreateBuilder<int,ImmutableArray<UpgradeWeight>>();
        for(int at=0;at<tokens.Length;)
        {
            int rarity=Array.FindIndex(labels,label=>tokens[at]=="`["+label+"]`");
            if(rarity<0||rarities.ContainsKey(rarity))throw Invalid("rarity label or duplicate");
            at++;string close="`[/"+labels[rarity]+"]`";
            var weights=ImmutableArray.CreateBuilder<UpgradeWeight>();long total=0;
            while(at<tokens.Length&&tokens[at]!=close)
            {
                if(at+1>=tokens.Length||!int.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out int level)
                    ||level is <0 or >31||!int.TryParse(tokens[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out int weight)
                    ||weight<0||(total+=weight)>int.MaxValue)throw Invalid("upgrade pair");
                weights.Add(new((byte)level,weight));at+=2;
            }
            if(at>=tokens.Length)throw Invalid("unclosed rarity");
            at++;rarities.Add(rarity,weights.ToImmutable());
        }
        var rateTokens=rateBody.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(rateTokens.Length>4096||rateTokens.Length%2!=0)throw Invalid("gap rate width");
        var rates=ImmutableArray.CreateBuilder<GapRate>();int? previous=null;
        for(int at=0;at<rateTokens.Length;at+=2)
        {
            if(!int.TryParse(rateTokens[at],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int gap)
                ||!float.TryParse(rateTokens[at+1],NumberStyles.Float,CultureInfo.InvariantCulture,out float factor)
                ||!float.IsFinite(factor)||factor<0||previous is {} prior&&gap>=prior)throw Invalid("gap rate order or value");
            rates.Add(new(gap,factor));previous=gap;
        }
        foreach(var rate in rates)
        {
            float first=1000f*rate.Factor;
            if(!float.IsFinite(first)||first>=2147483648f||(long)first+4000>int.MaxValue)
                throw Invalid("unrepresentable quality pool");
        }
        foreach(var weights in rarities.Values.Where(row=>!row.IsEmpty))
            foreach(var rate in rates)
            {
                float first=(float)weights[0].Weight*rate.Factor;
                if(!float.IsFinite(first)||first>=2147483648f
                    ||weights.Sum(row=>(long)row.Weight)-weights[0].Weight+(long)first>int.MaxValue)
                    throw Invalid("unrepresentable scaled pool");
            }
        // Missing legacy sections are inactive, not a server-owned replacement pool.
        string identity=Policy+"\n"+sourceHash.ToUpperInvariant()+"\n"+(damagedRatio?.ToString(CultureInfo.InvariantCulture)??"absent")+"\n"+string.Join(' ',QualitySeeds)+"\n"+string.Join("\n",rarities.OrderBy(r=>r.Key)
            .Select(r=>r.Key+":"+string.Join(' ',r.Value.Select(w=>w.Level+":"+w.Weight))))
            +"\n"+string.Join(' ',rates.Select(r=>r.Gap+":"+r.Factor.ToString("R",CultureInfo.InvariantCulture)));
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),rarities.ToImmutable(),rates.ToImmutable(),damagedRatio);
    }

    // New creation callers bind this rule separately from their probability,
    // category and quality streams. No shared mutable/global RNG is introduced.
    internal string BindInitialDurability(string sourceHash)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourceHash+"\ninitial-durability-callers-reference/v1\n"+InitialDurabilityHash)));

    public ushort RollInitialDurability(ushort maximum,Func<ulong,ulong> draw)
    {
        // The pinned create_item(type1) reference reads an integer percentage,
        // truncates a float32 loss budget, then subtracts a random percentage.
        // Its global RNG is not the inclusive CMTRand used by upgrade pools.
        // Preserve the dominant [0,100) branch under the authorized local
        // reconstruction; exact N9/global random bitstream remains unproven.
        if(maximum==0||DamagedEquipmentRatio is null or 100)return maximum;
        ulong roll=draw(100);
        if(roll>=100)throw Invalid("durability draw outside frozen percentage domain");
        int budget=(int)((float)maximum*((100-DamagedEquipmentRatio.Value)/100f));
        float deduction=(float)budget*((float)roll/-100f);
        int result=(int)((float)maximum+deduction);
        // Zero is a valid result in the reference; only negative results become1.
        return checked((ushort)(result<0?1:Math.Min(result,maximum)));
    }

    public float LookupFactor(int gap)
    {
        if(Rates.IsEmpty)return 1;
        if(gap>Rates[0].Gap)return Rates[0].Factor;
        if(gap<Rates[^1].Gap)return Rates[^1].Factor;
        foreach(var row in Rates)if(row.Gap==gap)return row.Factor;
        return 1; // The reconstructed caller does not interpolate missing interior keys.
    }

    public uint RollQuality(int gap,Func<ulong,ulong> draw)
    {
        // The older caller returns the first seed without drawing when the
        // level-gap vector is absent. Its five base weights are code-level
        // defaults (1000 each), not a newly invented PVF probability section.
        if(Rates.IsEmpty)return QualitySeeds[0];
        int first=(int)(1000f*LookupFactor(gap));
        ulong bound=checked((ulong)first+4001),roll=draw(bound);
        if(roll>=bound)throw Invalid("quality draw outside frozen weighted domain");
        ulong cumulative=checked((ulong)first);
        for(int at=0;at<QualitySeeds.Length;at++)
        {
            if(roll<=cumulative)return QualitySeeds[at];
            cumulative+=1000;
        }
        throw Invalid("quality weighted result missing");
    }

    public byte Roll(int rarity,int gap,Func<ulong,ulong> draw)
    {
        // The native [drop upgrade rarity] table declares only the eight
        // named labels common..mythology (rarity 0..7). 34.3.5.6's ninth
        // drop-rarity column is not a declared upgrade-weight bucket.
        if(rarity is <0 or >7)throw Invalid("rarity input");
        if(!Rarities.TryGetValue(rarity,out var weights)||weights.IsEmpty)return 0;
        long total=weights.Sum(row=>(long)row.Weight);
        if(total==0)return 0;
        float first=(float)weights[0].Weight*LookupFactor(gap);
        if(!float.IsFinite(first)||first<0||first>=2147483648f)throw Invalid("scaled first weight");
        int adjusted=(int)first;total=total-weights[0].Weight+adjusted;
        if(total>int.MaxValue)throw Invalid("scaled total weight");
        // The older generator uses randInt(total) and <= cumulative. Preserve
        // that inclusive domain explicitly; this is not the million-denominator
        // independent table. Its exact N9 RNG/caller remains unproven.
        ulong bound=checked((ulong)total+1),roll=draw(bound);
        if(roll>=bound)throw Invalid("draw outside frozen weighted domain");
        ulong cumulative=0;
        for(int at=0;at<weights.Length;at++)
        {
            cumulative+=checked((ulong)(at==0?adjusted:weights[at].Weight));
            if(roll<=cumulative)return weights[at].Level;
        }
        throw Invalid("weighted result missing");
    }
    private static InvalidDataException Invalid(string reason)=>new("PVF ordinary equipment generation: "+reason);
}
