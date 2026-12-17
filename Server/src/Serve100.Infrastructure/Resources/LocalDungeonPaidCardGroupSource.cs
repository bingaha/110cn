using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen normal paid-card group source. Profile1/event and the
/// fourth-column/group link use the authorized older-caller/PVF recovery;
/// dedicated raid, premium and event context owners are not inferred here.</summary>
internal sealed class LocalDungeonPaidCardGroupSource
{
    private sealed record Dungeon(uint Id,string Hash,uint? Type,string RawType);
    internal sealed record Choice(LocalItemTemplate Template,uint Quantity);
    private readonly ImmutableDictionary<uint,LocalDungeonClearRewardSource.SpecificGoldcardGroup> _groups;
    private readonly ImmutableDictionary<uint,Dungeon> _dungeons;
    private readonly ImmutableDictionary<uint,LocalItemTemplate> _templates;
    private readonly ImmutableDictionary<uint,LocalDungeonCardLuckItem> _luck;
    public string Hash {get;}
    public int GroupCount=>_groups.Count;
    public int TemplateCount=>_templates.Count;
    internal LocalDungeonCardLuckItem? LuckMetadata(LocalItemTemplate template)=>_luck.GetValueOrDefault(template.TemplateId);

    private LocalDungeonPaidCardGroupSource(string clear,string clearHash,IEnumerable<(uint Id,string Text,string Hash)> dungeons,
        IEnumerable<LocalItemTemplate> templates,IEnumerable<LocalDungeonCardLuckItem>? luck=null)
    {
        if(clear.Length>1024*1024||!ValidHash(clearHash))throw new InvalidDataException("Paid group source lacks its bounded PVF identity");
        _groups=LocalDungeonClearRewardSource.ParseSpecificGoldcardGroups(LocalGameplayResourceText.Section(clear,"specific goldcard group"))
            .ToImmutableDictionary(group=>group.Group);
        var rows=dungeons.Take(4097).Select(row=>Read(row.Id,row.Text,row.Hash)).ToArray();
        if(rows.Length>4096||rows.Select(row=>row.Id).Distinct().Count()!=rows.Length)throw new InvalidDataException("Paid group dungeon identities exceed bounds or repeat");
        _dungeons=rows.ToImmutableDictionary(row=>row.Id);
        _templates=templates.ToImmutableDictionary(template=>template.TemplateId);
        var referenced=_groups.Values.SelectMany(group=>group.Items).Select(item=>item.Item).ToHashSet();
        if(_templates.Any(pair=>!referenced.Contains(pair.Key)||!Supported(pair.Value)))
            throw new InvalidDataException("Paid group acquired an unqualified template");
        _luck=(luck??[]).ToImmutableDictionary(row=>row.Item);
        if(_templates.Values.Any(t=>t.Kind!=LocalItemKind.Stackable&&!_luck.ContainsKey(t.TemplateId))
            ||_luck.Any(pair=>!_templates.TryGetValue(pair.Key,out var item)||item.Kind==LocalItemKind.Stackable
                ||pair.Value.Grade is <1 or >255||pair.Value.Rarity is <0 or >8))
            throw new InvalidDataException("Paid group equipment lost its grade/rarity qualification");
        string identity="NormalPaidGroup/v1;profile1-event-reference;fourth-column-group-reference;normal-default-type0-only;weighted-rows;retain-unavailable-no-reroll;static-intact-acquisition\n"
            +clearHash+"\n"+JsonSerializer.Serialize(_groups.OrderBy(pair=>pair.Key))+"\n"+JsonSerializer.Serialize(rows.OrderBy(row=>row.Id))
            +"\n"+JsonSerializer.Serialize(_templates.OrderBy(pair=>pair.Key))+"\n"+JsonSerializer.Serialize(_luck.OrderBy(pair=>pair.Key));
        Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
    internal static LocalDungeonPaidCardGroupSource Parse(string clear,string clearHash,IEnumerable<(uint Id,string Text,string Hash)> dungeons,
        IEnumerable<LocalItemTemplate> templates,IEnumerable<LocalDungeonCardLuckItem>? luck=null)=>new(clear,clearHash,dungeons,templates,luck);

    internal static LocalDungeonPaidCardGroupSource Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items,string clear,string clearHash,
        IEnumerable<LocalDungeonDefinition> definitions,ImmutableArray<LocalDungeonPaidCardProbabilityRow> profile)
    {
        var groups=LocalDungeonClearRewardSource.ParseSpecificGoldcardGroups(LocalGameplayResourceText.Section(clear,"specific goldcard group"));
        var active=profile.Where(row=>row.SpecialGroup!=0).Select(row=>row.SpecialGroup).ToHashSet();
        if(active.Count==0)return new(clear,clearHash,[],[]);
        var index=resources.ReadIndex("dungeon",1024*1024).Entries;
        var sources=definitions.Select(d=>d.Id).Distinct().Order().Select(id=>
        {
            if(!index.TryGetValue(id,out string? path))throw new InvalidDataException("Paid group prepared dungeon has no PVF source: "+id);
            return (Id:id,Text:resources.ReadText(path,1024*1024),Hash:resources.Probe(path).Sha256);
        }).ToArray();
        var admitted=sources.Select(row=>Read(row.Id,row.Text,row.Hash)).Where(row=>row.Type is not null).Select(row=>row.Type!.Value).ToHashSet();
        var selected=groups.Where(group=>active.Contains(group.Group)&&group.DungeonTypes.Any(admitted.Contains))
            .SelectMany(group=>group.Items).Select(row=>row.Item).Distinct().ToArray();
        var stackable=resources.ReadCommerceIndex("stackable").Entries;var equipment=resources.ReadCommerceIndex("equipment").Entries;
        var allowed=selected.Where(id=>(stackable.TryGetValue(id,out var path)||equipment.TryGetValue(id,out path))
            &&!path.Replace('\\','/').Split('/').Contains("event",StringComparer.OrdinalIgnoreCase));
        var prepared=LocalMonsterDropItemTemplates.Prepare(resources,items,allowed).Where(pair=>Supported(pair.Value)).ToImmutableDictionary();
        var luck=ImmutableArray.CreateBuilder<LocalDungeonCardLuckItem>();
        foreach(var template in prepared.Values.Where(t=>t.Kind!=LocalItemKind.Stackable))
        {
            string script=resources.ReadText(equipment[template.TemplateId],1024*1024);
            var grade=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(script,"grade"));
            var rarity=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(script,"rarity"));
            if(grade.Length!=1||rarity.Length!=1)throw new InvalidDataException("Paid group equipment metadata is incomplete");
            luck.Add(new(template.TemplateId,grade[0],rarity[0]));
        }
        return new(clear,clearHash,sources,prepared.Values,luck);
    }

    internal Choice? Select(uint dungeon,uint groupId,Func<ulong,ulong> random,out string reason)
    {
        if(!_groups.TryGetValue(groupId,out var group)){reason="paid-card-group-absent";return null;}
        if(!_dungeons.TryGetValue(dungeon,out var source)||source.Type is not uint type||!group.DungeonTypes.Contains(type))
        {reason="paid-card-group-dungeon-unavailable";return null;}
        ulong total=0;foreach(var row in group.Items)total=checked(total+row.Weight);
        if(total==0){reason="paid-card-group-empty";return null;}
        ulong pick=random(total);if(pick>=total)throw new InvalidDataException("Paid group draw exceeds its frozen weight range");
        foreach(var row in group.Items)
        {
            if(pick>=row.Weight){pick-=row.Weight;continue;}
            if(!_templates.TryGetValue(row.Item,out var template)||row.Quantity>1000000
                ||template.Kind!=LocalItemKind.Stackable&&row.Quantity!=1)
            {reason="paid-card-group-item-unavailable";return null;}
            reason="";return new(template,row.Quantity);
        }
        throw new InvalidDataException("Paid group weights have no selected row");
    }
    private static Dungeon Read(uint id,string text,string hash)
    {
        if(id==0||text.Length>1024*1024||!ValidHash(hash))throw new InvalidDataException("Paid group dungeon source is invalid");
        string raw=LocalGameplayResourceText.Section(text,"dungeon type").Trim();
        // Only the ordinary default is admitted. Unknown explicit types stay
        // unknown; no normal/raid/event identity is guessed from an ID or level.
        uint? type=raw is "" or "`normal`" or "`[normal]`"?0u:null;
        return new(id,hash.ToUpperInvariant(),type,raw);
    }
    private static bool Supported(LocalItemTemplate template)=>LocalMonsterDropItemTemplates.Supported(template)&&!LocalDungeonDropRules.HasLifetime(template);
    private static bool ValidHash(string hash)=>hash.Length==64&&hash.All(Uri.IsHexDigit);
}
