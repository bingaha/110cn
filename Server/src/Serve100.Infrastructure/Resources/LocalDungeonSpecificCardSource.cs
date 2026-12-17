using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>The older clear-card specific branch reads the dungeon [item]
/// map, not [clear reward item] or the special-card tables. Its100-point
/// cumulative domain retains empty and unsupported outcomes.</summary>
internal sealed class LocalDungeonSpecificCardSource
{
    private const string Policy="DungeonSpecificFreeCard/older-item-map-reference/v1;fixed100;one-based-lower-bound;first-duplicate-key;zero-item-skipped;stop-after-over100;unavailable-no-reroll;no-event-assets";
    private sealed record Row(int Maximum,int Item);
    private sealed record Dungeon(uint Id,string Hash,ImmutableArray<Row> Rows);
    private readonly ImmutableDictionary<uint,Dungeon> _dungeons;
    private readonly ImmutableDictionary<uint,LocalItemTemplate> _templates;
    private readonly ImmutableDictionary<uint,LocalDungeonCardLuckItem> _luck;
    internal LocalDungeonCardLuckItem? LuckMetadata(LocalItemTemplate template)=>_luck.GetValueOrDefault(template.TemplateId);
    public string Hash {get;}
    public int DungeonCount=>_dungeons.Count;

    private LocalDungeonSpecificCardSource(ImmutableArray<Dungeon> dungeons,ImmutableDictionary<uint,LocalItemTemplate> templates,
        ImmutableDictionary<uint,LocalDungeonCardLuckItem>? luck=null)
    {
        _luck=luck??ImmutableDictionary<uint,LocalDungeonCardLuckItem>.Empty;
        if(_luck.Any(pair=>!templates.TryGetValue(pair.Key,out var item)||item.Kind==LocalItemKind.Stackable
            ||pair.Value.Item!=pair.Key||pair.Value.Grade is <1 or >255||pair.Value.Rarity is <0 or >8))
            throw new InvalidDataException("Specific card luck metadata is outside its equipment source");
        var selected=dungeons.SelectMany(d=>d.Rows).Where(row=>row.Item>0).Select(row=>(uint)row.Item).ToHashSet();
        if(templates.Any(pair=>!Supported(pair.Value))||templates.Keys.Any(id=>!selected.Contains(id)))
            throw new InvalidDataException("Specific free-card template is unsupported or outside its source");
        _dungeons=dungeons.ToImmutableDictionary(row=>row.Id);_templates=templates;
        string identity=Policy+"\n"+JsonSerializer.Serialize(dungeons.OrderBy(row=>row.Id))+"\n"
            +JsonSerializer.Serialize(templates.OrderBy(pair=>pair.Key));
        if(!_luck.IsEmpty)identity+="\ncard-luck-metadata|"+JsonSerializer.Serialize(_luck.OrderBy(pair=>pair.Key));
        Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    public static LocalDungeonSpecificCardSource Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {
        var index=resources.ReadIndex("dungeon",1024*1024).Entries;
        if(index.Count>4096)throw new InvalidDataException("Specific free-card dungeon index exceeds preparation bounds");
        var dungeons=ImmutableArray.CreateBuilder<Dungeon>();
        foreach(var entry in index.Where(row=>row.Key is >0 and <=uint.MaxValue).OrderBy(row=>row.Key))
        {
            string text=resources.ReadText(entry.Value,1024*1024);
            var dungeon=Read((uint)entry.Key,text,resources.Probe(entry.Value).Sha256);
            if(!dungeon.Rows.IsEmpty)dungeons.Add(dungeon);
        }
        if(dungeons.Sum(row=>row.Rows.Length)>65536)
            throw new InvalidDataException("Specific free-card rows exceed preparation bounds");
        var ids=dungeons.SelectMany(row=>row.Rows).Where(row=>row.Item>0).Select(row=>(uint)row.Item).Distinct().ToArray();
        if(ids.Length==0)return new(dungeons.ToImmutable(),ImmutableDictionary<uint,LocalItemTemplate>.Empty);
        var stackable=resources.ReadCommerceIndex("stackable").Entries;
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        // A non-event clear owner must not open event acquisition just because
        // a shared resource points at an event-owned template.
        var allowed=ids.Where(id=>(stackable.TryGetValue(id,out var path)||equipment.TryGetValue(id,out path))
            &&!path.Replace('\\','/').Split('/').Contains("event",StringComparer.OrdinalIgnoreCase));
        var templates=LocalMonsterDropItemTemplates.Prepare(resources,items,allowed)
            .Where(pair=>Supported(pair.Value)).ToImmutableDictionary();
        var luck=ImmutableDictionary.CreateBuilder<uint,LocalDungeonCardLuckItem>();
        foreach(var pair in templates.Where(pair=>pair.Value.Kind!=LocalItemKind.Stackable))
        {
            string text=resources.ReadText(equipment[pair.Key],1024*1024);
            var grade=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"grade"));
            var rarity=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"rarity"));
            if(grade.Length!=1||rarity.Length!=1)throw new InvalidDataException("Specific card equipment grade or rarity is incomplete");
            luck.Add(pair.Key,new(pair.Key,grade[0],rarity[0]));
        }
        return new(dungeons.ToImmutable(),templates,luck.ToImmutable());
    }

    internal static LocalDungeonSpecificCardSource Parse(IEnumerable<(uint Id,string Text,string Hash)> sources,
        IEnumerable<LocalItemTemplate> templates,IEnumerable<LocalDungeonCardLuckItem>? luck=null)
    {
        var rows=sources.Take(4097).Select(row=>Read(row.Id,row.Text,row.Hash)).ToImmutableArray();
        if(rows.Length>4096||rows.Select(row=>row.Id).Distinct().Count()!=rows.Length
            ||rows.Sum(row=>row.Rows.Length)>65536)
            throw new InvalidDataException("Specific free-card source identity or capacity is invalid");
        return new(rows.Where(row=>!row.Rows.IsEmpty).ToImmutableArray(),templates.ToImmutableDictionary(row=>row.TemplateId),luck?.ToImmutableDictionary(row=>row.Item));
    }

    private static bool Supported(LocalItemTemplate template)=>LocalMonsterDropItemTemplates.Supported(template)
        &&!LocalDungeonDropRules.HasLifetime(template);

    private static Dungeon Read(uint id,string text,string hash)
    {
        if(id==0||text.Length>1024*1024||hash.Length!=64||!hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Specific free-card source is outside bounds or lacks a raw hash");
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"item"));
        if(values.Length%2!=0||values.Length>512)
            throw new InvalidDataException("Dungeon [item] requires bounded item and percentage pairs");
        var rows=ImmutableArray.CreateBuilder<Row>();int total=0;
        for(int at=0;at<values.Length;at+=2)
        {
            int item=values[at],weight=values[at+1];
            if(item< -2||weight<0)throw new InvalidDataException("Dungeon [item] has an unsupported item or negative percentage");
            if(item==0)continue;
            try{total=checked(total+weight);}catch(OverflowException error)
            {throw new InvalidDataException("Dungeon [item] cumulative percentage overflows",error);}
            // std::map::insert keeps its first value for a repeated threshold.
            if(rows.Count==0||rows[^1].Maximum!=total)rows.Add(new(total,item));
            if(total>100)break;
        }
        return new(id,hash.ToUpperInvariant(),rows.ToImmutable());
    }

    public LocalItemTemplate? Select(uint dungeon,uint roll)
    {
        if(roll>=100)throw new InvalidDataException("Specific free-card draw is outside its100-point domain");
        if(!_dungeons.TryGetValue(dungeon,out var source))return null;
        uint key=roll+1;
        foreach(var row in source.Rows)
            if(row.Maximum>=key)return row.Item>0?_templates.GetValueOrDefault((uint)row.Item):null;
        return null;
    }
}
