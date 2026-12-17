using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalClient110EpicDropCatalog
{
    private const string RulesPath = "etc/economy1215/drop.etc";
    private readonly DropSettings _settings;

    public decimal EquipmentRate => _settings.Rate("equipment") / (decimal)ProbabilityDenominator;

    // Optional server-specific additions. Only absence selects the base PVF tables.
    internal static string? ReadOverrides(PvfResourceProvider resources)
    {
        try { return resources.ReadText(RulesPath,128 * 1024); }
        catch (FileNotFoundException ex) when (ex.FileName == RulesPath) { return null; }
    }

    internal static LocalArbitratorGaugeRules.Thresholds? ReadPillarThresholds(PvfResourceProvider resources)
        => ReadOverrides(resources) is { } text ? DropSettings.Parse(text).Pillar : null;

    internal static ImmutableDictionary<uint,uint> ReadGold(PvfResourceProvider resources)
        => ReadOverrides(resources) is { } text ? ParseGold(text) : ImmutableDictionary<uint,uint>.Empty;

    public static ImmutableDictionary<uint,uint> ParseGold(string source)
    {
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(source,"gold"));
        if(values.IsEmpty || values.Length%2!=0)
            throw new InvalidDataException($"{RulesPath}: expected dungeon and gold factor pairs");
        var result=ImmutableDictionary.CreateBuilder<uint,uint>();
        for(int i=0;i<values.Length;i+=2)
        {
            if(values[i]<=0 || values[i+1]<=0 || LocalStormLaneRules.Supported((uint)values[i])
                || !result.TryAdd((uint)values[i],(uint)values[i+1]))
                throw new InvalidDataException($"{RulesPath}: invalid or duplicate gold row {i/2+1}");
        }
        return result.ToImmutable();
    }

    private sealed record MaterialRule(string Scene, uint Low, uint High, uint Item, uint Alternative,
        uint Normal, uint Pity, uint Min, uint Max, uint Step, bool Bonus)
    {
        public uint Quantity(LocalDungeonDropCatalog.StableDraw random)
            => Min == Max ? Min : Min + Step * checked((uint)random.Next((Max - Min) / Step + 1UL));
    }

    private sealed class DropSettings
    {
        private readonly Dictionary<string,uint[]> rates = new(StringComparer.Ordinal);
        private readonly List<MaterialRule> materials = [];
        private readonly Dictionary<uint,LocalItemTemplate> templates = [];
        public required string Source { get; init; }
        public IEnumerable<uint> MaterialIds => materials.SelectMany(m => new[]{m.Item,m.Alternative}).Where(id=>id!=0).Distinct();
        public uint Rate(string name, int index = 0) => rates[name][index];
        public LocalArbitratorGaugeRules.Thresholds Pillar => new(
            Rate("pillar_thresholds"),Rate("pillar_thresholds",1),Rate("pillar_thresholds",2));

        public static DropSettings Parse(string source)
        {
            var result = new DropSettings { Source = source };
            var tokens = LocalGameplayResourceText.Section(source,"rates").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            int at = 0;
            while(at < tokens.Length)
            {
                var key = LocalGameplayResourceText.Tag(tokens[at++]);
                int width = key switch
                {
                    "boss" or "elite" or "normal" or "advanced" or "twilight" or "wrath" or "custom" => 5,
                    "specific" or "ticket" or "rare" or "unique" or "pillar_custom" or "pillar_legend"
                        or "pillar_unique" or "pillar_pity_count" or "equipment" => 1,
                    "pillar_ticket" => 2,
                    "pillar_thresholds" => 3,
                    _ => throw new InvalidDataException($"{RulesPath}: unknown rate {key}")
                };
                uint max = key switch
                {
                    "boss" or "elite" or "normal" or "advanced" or "twilight" or "wrath" or "equipment" => 40000,
                    "pillar_pity_count" => 4,
                    _ => ProbabilityDenominator
                };
                var values = new uint[width];
                for(int i=0;i<width;i++)
                    if(at>=tokens.Length || !uint.TryParse(tokens[at++],NumberStyles.None,CultureInfo.InvariantCulture,out values[i]) || values[i]>max)
                        throw new InvalidDataException($"{RulesPath}: invalid {key} column {i}");
                if(!result.rates.TryAdd(key,values)) throw new InvalidDataException($"{RulesPath}: duplicate {key}");
            }
            if(result.rates.Count!=18 || result.Pillar.Double > result.Pillar.Bonus || result.Pillar.Bonus > result.Pillar.Single)
                throw new InvalidDataException($"{RulesPath}: missing rates or invalid pillar thresholds");

            var rows = LocalGameplayResourceText.Section(source,"materials").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(rows.Length==0 || rows.Length%11!=0) throw new InvalidDataException($"{RulesPath}: invalid material table width");
            for(int i=0;i<rows.Length;i+=11)
            {
                string scene=LocalGameplayResourceText.Tag(rows[i]);
                if(scene is not ("normal" or "advanced" or "wrath" or "castle_trash" or "pillar" or "abyss" or "seon" or "seon_boss")
                   && (!uint.TryParse(scene,NumberStyles.None,CultureInfo.InvariantCulture,out uint id) || id==0))
                    throw new InvalidDataException($"{RulesPath}: unknown scene {scene}");
                var v = new uint[10];
                for(int j=0;j<v.Length;j++)
                    if(!uint.TryParse(rows[i+j+1],NumberStyles.None,CultureInfo.InvariantCulture,out v[j]))
                        throw new InvalidDataException($"{RulesPath}: invalid material row {i/11+1}");
                if(v[0]>v[1] || v[1]>4 || v[2]==0 || v[4]>ProbabilityDenominator || v[5]>ProbabilityDenominator
                    || v[6]==0 || v[6]>v[7] || v[8]==0 || (v[7]-v[6])%v[8]!=0 || v[9]>1 || (v[9]==1 && scene!="pillar"))
                    throw new InvalidDataException($"{RulesPath}: invalid material range {i/11+1}");
                result.materials.Add(new(scene,v[0],v[1],v[2],v[3],v[4],v[5],v[6],v[7],v[8],v[9]==1));
            }
            return result;
        }

        public void Bind(Func<uint,LocalItemTemplate?> resolve, bool strict)
        {
            foreach(uint id in MaterialIds)
            {
                if(ResolveSupportedMaterial(resolve(id)) is {} item)
                {
                    if(materials.Any(r=>(r.Item==id || r.Alternative==id) && r.Max>item.StackLimit))
                        throw new InvalidDataException($"{RulesPath}: quantity exceeds stack limit for {id}");
                    templates.Add(id,item);
                }
                else if(strict)
                    throw new InvalidDataException($"{RulesPath}: unsupported material {id}");
            }
        }

        public List<LocalItemTemplate> BonusPool(int difficulty) => materials
            .Where(r=>r.Bonus && difficulty>=r.Low && difficulty<=r.High && templates.ContainsKey(r.Item))
            .Select(r=>templates[r.Item]).ToList();

        public bool Roll(string scene, int difficulty, LocalDungeonDropCatalog.StableDraw random,
            ImmutableArray<LocalDungeonDropReward>.Builder rewards, bool pity=false)
        {
            bool gotBonus=false;
            foreach(var row in materials)
            {
                if(row.Scene!=scene || difficulty<row.Low || difficulty>row.High) continue;
                if(!templates.TryGetValue(row.Item,out var item)) continue;
                uint chance=pity ? row.Pity : row.Normal;
                if(chance<ProbabilityDenominator && random.Next(ProbabilityDenominator)>=chance) continue;
                if(row.Alternative!=0 && templates.TryGetValue(row.Alternative,out var other) && random.Next(2)==0) item=other;
                AddMaterialReward(rewards,item,row.Quantity(random));
                gotBonus|=row.Bonus;
            }
            return gotBonus;
        }
    }
}
