using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Only startup preparation reads PVF. Quotes and transaction revalidation use frozen definitions.</summary>
public sealed partial class LocalEquipmentCraftCatalog : ILocalEquipmentCraftCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly LocalCommerceCatalog? _commerce;
    private ImmutableDictionary<uint,LocalEquipmentCraftEquipmentDefinition> _equipment=ImmutableDictionary<uint,LocalEquipmentCraftEquipmentDefinition>.Empty;
    private ImmutableDictionary<uint,LocalEquipmentTicketDefinition> _tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty;
    private ImmutableDictionary<uint,LocalEquipmentPortableDefinition> _portableDevices=ImmutableDictionary<uint,LocalEquipmentPortableDefinition>.Empty;
    private ImmutableDictionary<uint,LocalEquipmentProtectionDefinition> _protectionTickets=ImmutableDictionary<uint,LocalEquipmentProtectionDefinition>.Empty;
    public const uint SacredAmplifyProtectionTemplateId=10007370;
    // Event-only tickets are not part of ordinary acquisition catalogs. Preparse
    // their resource effects so a granted instance can always be used.
    public static readonly ImmutableArray<uint> TicketTemplateIds=
    [
        // Fixed event tickets (+3/+5/+7/+10/+12).
        8233,8234,8235,8236,8237,8324,
        // Probability event tickets (1/5/10/30/50/90%) and their 30-day forms.
        8308,8309,8310,8311,8312,8313,8314,8315,8316,8317,8318,8319,8320,8321,8322,8323,
        8440,8441,8442,8443,8444,8445,8446,8447,8448,8449,8450,8451,8452,8453,8454,8455,
        // 30-day named tickets: +7/+10/+11/+12 at 30/50/70/90%.
        10008086,10008087,10008088,10008089,10008090,10008091,10008092,10008093,10008094,
        10008095,10008096,10008097,10008098,10008099,10008100,10008101,10008102,10008103,
        10008104,10008105,10008106,10008107,
        // Named emerald +12 reinforcement tickets, including mail and timed variants.
        // Freeze effects before an online grant introduces the first saved instance.
        490705955,490706453,490706482,490707448,490708597,490708617,
        // Amplification books and the existing event-only entries.
        8238,490017081,490017082,490017083,
        // Sacred amplify protection ticket (tradable, preserves amplification level on +10+ failure).
        SacredAmplifyProtectionTemplateId,
        // Logged native C1538 source: one-use texture converter.
        TextureVoucherTemplateId,InheritanceVoucherTemplateId
    ];
    public LocalEquipmentCraftCatalog(PvfResourceProvider resources,LocalCommerceCatalog? commerce=null)
    {_resources=new(resources);_commerce=commerce;}
    internal LocalEquipmentCraftCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public static LocalEquipmentCraftCatalog Parse(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices,ResourceBudgetPolicy? budgetPolicy=null)
        =>new(new CommerceResourceTexts(texts,indices,budgetPolicy));
    public IEnumerable<uint> TemplateIds=>UpgradeResourceItems.Concat(DestructionTemplateIds).Concat(TextureTemplateIds).Concat(EpicExchangeTemplateIds).Concat(SelectionResourceItems).Concat(AmalgamationMaterialIds).Concat(InheritanceMaterialIds).Concat(_enchants.Keys)
        .Concat(_protectionTickets.Keys)
        .Concat(_enchants.Values.Where(row=>row.RandomTitle is not null)
            .SelectMany(row=>row.TargetTemplateIds.Concat(row.LimitedTemplateIds))).Distinct();
    private string EquipmentCacheNamespace => _resources.BudgetPolicy.IsClient110 ? "craft-equipment-v3-110" : "craft-equipment";
    private string EquipmentBatchCacheNamespace => _resources.BudgetPolicy.IsClient110 ? "craft-equipment-batch-v3-110" : "craft-equipment-batch-v1";
    public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)
    {
        if(_equipment.TryGetValue(id,out var existing))return existing;
        if(_resources.TryResolve("equipment",id) is not {} path)return null;
        lock(_enchantGate)
        {
            if(_equipment.TryGetValue(id,out existing))return existing;
            var prepared=_resources.Cached(EquipmentCacheNamespace,id.ToString(CultureInfo.InvariantCulture)+"|"+path,
                ()=>new EquipmentPreparation(ReadEquipment(id,path)));
            if(prepared.Definition is not {} equipment)return null;
            _equipment=_equipment.Add(id,equipment);
            PrepareDestruction(_equipment.Keys);
            return equipment;
        }
    }
    public LocalEquipmentTicketDefinition? FindEquipmentTicket(uint id)
    {
        if(_tickets.TryGetValue(id,out var existing))return existing;
        lock(_enchantGate)
        {
            if(_tickets.TryGetValue(id,out existing))return existing;
            PrepareTickets([id]);
            return _tickets.GetValueOrDefault(id);
        }
    }
    public LocalEquipmentPortableDefinition? FindPortableDevice(uint id)
    {
        if(_portableDevices.TryGetValue(id,out var existing))return existing;
        lock(_enchantGate)
        {
            if(_portableDevices.TryGetValue(id,out existing))return existing;
            PrepareTickets([id]);
            return _portableDevices.GetValueOrDefault(id);
        }
    }
    public LocalEquipmentProtectionDefinition? FindProtectionTicket(uint id)
    {
        if(_protectionTickets.TryGetValue(id,out var existing))return existing;
        lock(_enchantGate)
        {
            if(_protectionTickets.TryGetValue(id,out existing))return existing;
            PrepareTickets([id]);
            return _protectionTickets.GetValueOrDefault(id);
        }
    }

    private sealed record EquipmentPreparation(LocalEquipmentCraftEquipmentDefinition? Definition);
    private sealed record CachedEquipmentBatch(LocalEquipmentCraftEquipmentDefinition[] Items);

    public int Prepare(IEnumerable<uint> ids)
    {
        lock(_enchantGate)
        {
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        PrepareUpgradeRules();
        void Optional110(Action work){if(!isClient110){work();return;}try{work();}catch(InvalidDataException){}catch(FileNotFoundException){}}
        Optional110(PrepareTextureRules);Optional110(PrepareEpicExchangeRules);Optional110(PrepareAmalgamationRules);Optional110(PrepareInheritanceRules);
        var all=ids.Distinct().ToArray();var next=_equipment.ToBuilder();
        var pending=new List<(uint Id,string Path)>();
        foreach(uint id in all)
        {
            if(next.ContainsKey(id) || _resources.TryResolve("equipment",id) is not {} path)continue;
            pending.Add((id,path));
        }
        if(pending.Count==1)
        {
            var (id,path)=pending[0];
            var prepared=_resources.Cached(EquipmentCacheNamespace,id.ToString(CultureInfo.InvariantCulture)+"|"+path,
                ()=>new EquipmentPreparation(ReadEquipment(id,path)));
            if(prepared.Definition is {} equipment)next.Add(id,equipment);
        }
        else if(pending.Count>1)
        {
            var batch=_resources.Cached(EquipmentBatchCacheNamespace,CommerceResourceTexts.KeyHash(pending.Select(row=>row.Id)),()=>
            {
                var found=new List<LocalEquipmentCraftEquipmentDefinition>(pending.Count);
                if(pending.Count>128)
                {
                    ResourcePreparationBatch.Run(pending,row=>ReadEquipment(row.Id,row.Path),equipment=>
                    {
                        if(equipment is not null)found.Add(equipment);
                    });
                }
                else
                {
                    foreach(var (id,path) in pending)
                    {
                        if(ReadEquipment(id,path) is {} equipment)found.Add(equipment);
                    }
                }
                return new CachedEquipmentBatch(found.ToArray());
            },replaceCategory:pending.Count>=4096);
            foreach(var equipment in batch.Items)next[equipment.TemplateId]=equipment;
        }
        _equipment=next.ToImmutable();Optional110(()=>PrepareTickets(all));Optional110(()=>PrepareEnchant(all));Optional110(()=>PrepareDestruction(_equipment.Keys));Optional110(()=>PrepareSelection(all));Optional110(()=>PrepareMythologyTransforms(all));return _equipment.Count;
        }
    }

    // Startup and on-demand bead preparation share this same immutable catalog.
    // Publish exact title dependencies before exposing the usable bead definition.
    private void PrepareTitleEnchantTargets(LocalEquipmentEnchantDefinition definition)
    {
        if(definition.RandomTitle is null)return;
        var next=_equipment.ToBuilder();var equipmentIndex=_resources.OptionalIndex("equipment");
        var targets=definition.TargetTemplateIds.IsEmpty?definition.LimitedTemplateIds
            :definition.LimitedTemplateIds.IsEmpty?definition.TargetTemplateIds
            :definition.TargetTemplateIds.Intersect(definition.LimitedTemplateIds).ToImmutableArray();
        foreach(uint id in targets)
        {
            if(next.ContainsKey(id)||equipmentIndex.GetValueOrDefault(id) is not {} path)continue;
            var prepared=_resources.Cached(EquipmentCacheNamespace,id.ToString(CultureInfo.InvariantCulture)+"|"+path,
                ()=>new EquipmentPreparation(ReadEquipment(id,path)));
            if(prepared.Definition is {EquipmentType:"[title name]",TargetEquipmentSlot:13} target)next.Add(id,target);
        }
        _equipment=next.ToImmutable();
    }

    private LocalEquipmentCraftEquipmentDefinition? ReadEquipment(uint id,string path)
    {
        try
        {
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            string text=_resources.Text(path);var match=Regex.Match(CommerceResourceTexts.Section(text,"equipment type").Trim(),@"^`(\[[^\]]+\])`(?:\s+\d+)?$");
            if(!match.Success)return null;
            string type=match.Groups[1].Value.ToLowerInvariant();
            short slot=type switch {"[weapon]"=>12,"[title name]"=>13,"[coat]"=>14,"[shoulder]"=>15,"[pants]"=>16,
                "[shoes]"=>17,"[waist]"=>18,"[amulet]"=>19,"[wrist]"=>20,"[ring]"=>21,"[support]"=>22,"[magic stone]"=>23,"[earring]"=>25,_=>-1};
            if(slot<0)return null;
            int Integer(string tag,int min,int max)
            {
                if(!int.TryParse(CommerceResourceTexts.Section(text,tag).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int value)
                    || value<min || value>max)throw new InvalidDataException("Craft equipment metadata is missing or invalid: "+tag);return value;
            }
            // Explicit PVF opt-outs cannot be lost during conversion to the ordinary template.
            // 110CN titles can carry upgrade opt-out markers while still accepting title beads.
            bool hasUpgradeOptOut=Regex.IsMatch(text,@"(?im)^\[(?:upgrade impossible|cannot upgrade|no upgrade|separate upgrade impossible)\]");
            if(hasUpgradeOptOut && !(isClient110 && slot==13))return null;
            string[] impossible=Regex.Matches(CommerceResourceTexts.Block(text,"impossible contents"),@"`([^`]+)`")
                .Select(m=>m.Groups[1].Value.ToLowerInvariant()).ToArray();
            int remodelGroup=0;string remodel=CommerceResourceTexts.Section(text,"remodel group").Trim();
            if(remodel.Length!=0 && (!int.TryParse(remodel,NumberStyles.None,CultureInfo.InvariantCulture,out remodelGroup)
                || remodelGroup is <1 or >255))
                throw new InvalidDataException("Craft equipment remodel group is invalid");
            bool canRemodel=!hasUpgradeOptOut && remodelGroup>0 && !impossible.Contains("remodel");
            // A remodel group makes the item a wisdom product: native quotes accept
            // exactly one of the ordinary upgrade methods or remodeling, never both.
            bool remodelOnly=remodelGroup>0;
            int minLevel=isClient110 && slot==13 && string.IsNullOrWhiteSpace(CommerceResourceTexts.Section(text,"minimum level"))
                ?1:Integer("minimum level",isClient110?0:1,isClient110?110:100);
            int grade=isClient110 && string.IsNullOrWhiteSpace(CommerceResourceTexts.Section(text,"grade"))
                ?0:Integer("grade",0,255);
            return new(id,_resources.Hash(path),type,slot,minLevel,grade,Integer("rarity",0,isClient110?8:7))
            {CanReinforce=!hasUpgradeOptOut && !remodelOnly && !impossible.Contains("upgrade"),
                CanAmplify=!hasUpgradeOptOut && !remodelOnly && !impossible.Contains("amplify upgrade"),
                CanForge=!hasUpgradeOptOut && !remodelOnly && !impossible.Contains("separate upgrade"),CanRemodel=canRemodel,
                RemodelGroup=canRemodel?remodelGroup:0,ArmorMaterial=slot is >=14 and <=18
                    && int.TryParse(CommerceResourceTexts.Section(text,"sub type").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int material)
                    && material is >=0 and <=4?material:null,
                InheritanceCategory=hasUpgradeOptOut||remodelOnly||impossible.Contains("inherit")
                    ||!AllowedInheritanceAttach(CommerceResourceTexts.Section(text,"attach type").Trim(),isClient110)?null:
                    slot==12 && !isClient110?type+"|"+CommerceResourceTexts.Section(text,"sub type").Trim()+"|"+CommerceResourceTexts.Block(text,"usable job").Trim():type,
                SupportsSirocoScent=slot==12&&SupportsSirocoScent(text)};
        }
        catch(InvalidDataException){return null;} // Unsupported metadata does not authorize crafting.
    }

    private static bool AllowedInheritanceAttach(string attachType,bool isClient110)
        =>attachType=="`[trade]`" || (isClient110 && attachType=="`[sealing]`");

    public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
    {
        if(command.Method is LocalEquipmentCraftMethod.Enchant or LocalEquipmentCraftMethod.Ticket)return;
        if(command.Method==LocalEquipmentCraftMethod.Texture&&command.PortableTemplateId>=0
            &&FindPortableDevice((uint)command.PortableTemplateId) is {Method:LocalEquipmentCraftMethod.Texture})return;
        if(command.Method==LocalEquipmentCraftMethod.Inheritance)
        {
            if(command.PortableTemplateId>=0)
            {
                if(_resources.BudgetPolicy.IsClient110)
                {
                    if(FindPortableDevice((uint)command.PortableTemplateId) is not {Method:LocalEquipmentCraftMethod.Inheritance})
                        throw new InvalidDataException("Portable inheritance source is not prepared");
                    return;
                }
                if(command.PortableTemplateId!=InheritanceVoucherTemplateId
                    ||!_portableDevices.TryGetValue(InheritanceVoucherTemplateId,out var voucher)||voucher.Method!=LocalEquipmentCraftMethod.Inheritance)
                    throw new InvalidDataException("Portable inheritance source is not prepared");
                return;
            }
            if(_resources.BudgetPolicy.IsClient110)return;
        }
        var merchantMethod=command.Method is LocalEquipmentCraftMethod.AmalgamationReroll or LocalEquipmentCraftMethod.AmalgamationSeparate?LocalEquipmentCraftMethod.Amalgamation:command.Method;
        (_commerce??throw new InvalidDataException("Craft merchant scenes are unavailable")).RequireCraft(character,merchantMethod,command.Npc,
            command.Method is (LocalEquipmentCraftMethod.Amalgamation or LocalEquipmentCraftMethod.AmalgamationSeparate)&&command.Mode==4,
            epicExchangeMode:command.Mode);
    }
}
