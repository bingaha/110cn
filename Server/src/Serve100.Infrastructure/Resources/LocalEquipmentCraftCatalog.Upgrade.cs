using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private UpgradeRules? _reinforcementRules;
    private UpgradeRules? _amplificationRules;
    private SafeUpgradeRules? _safeReinforcementRules;
    private SafeUpgradeRules? _safeAmplificationRules;
    private ForgeRules? _forgeRules;
    private RemodelRules? _remodelRules;
    private ImmutableArray<ushort> _amplificationBonuses=[];

    private ImmutableDictionary<uint,LocalPetAmplificationBonus> _amplificationPets=ImmutableDictionary<uint,LocalPetAmplificationBonus>.Empty;
    public LocalPetAmplificationBonus? FindPetAmplificationBonus(uint template)=>_amplificationPets.GetValueOrDefault(template);

    private ImmutableDictionary<uint,LocalPetAmplificationBonus> ReadAmplificationPets()
    {
        var bonuses=ImmutableDictionary.CreateBuilder<uint,LocalPetAmplificationBonus>();
        var index=_resources.OptionalIndex("equipment");
        foreach(uint id in new uint[]{400990277,400990278})
        {
            if(!index.TryGetValue(id,out var path) || _resources.OptionalText(path) is not {} text)continue;
            try
            {
                var script=CraftScript(text);
                if(CraftTokens(CraftField(script,"equipment type")) is not ["`[creature]`","0"])continue;
                var rates=CraftTokens(CraftField(script,"increase upgrade compound rate",optional:true));
                var costs=CraftTokens(CraftField(script,"upgrade cost discount",optional:true));
                int rate=rates.Length==2?CraftInt(rates[1],10000):0;
                int discount=costs.Length==3&&costs[2]=="1"?CraftInt(costs[0],100):0;
                if(rate>0 || discount>0)bonuses.Add(id,new(_resources.Hash(path),rate,discount));
            }
            catch(InvalidDataException) { } // An unsupported pet declaration grants no crafting bonus.
        }
        return bonuses.ToImmutable();
    }

    // One bounded startup snapshot; request handlers only consult these immutable rules.
    private void PrepareUpgradeRules()
    {
        if(_reinforcementRules is not null)return;
        const string normal="etc/upgrade.etc",amplify="etc/amplifyupgrade.etc",forge="etc/upgrade_separate.etc",remodel="etc/upgrade_remodel.etc";
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        string normalText=_resources.Text(normal),amplifyText=_resources.Text(amplify);
        string normalHash=_resources.Hash(normal),amplifyHash=_resources.Hash(amplify);
        var reinforcement=ParseUpgradeRules(normalText,"normal",normalHash,isClient110:isClient110);
        var amplification=ParseUpgradeRules(amplifyText,"amplify",amplifyHash,true,isClient110:isClient110);
        var safeReinforcement=isClient110?ParseSafeUpgradeRules(normalText,normalHash):null;
        var safeAmplification=isClient110?ParseSafeUpgradeRules(amplifyText,amplifyHash):null;
        var forging=ParseForgeRules(_resources.Text(forge),_resources.Hash(forge),isClient110:isClient110);
        var remodelling=ParseRemodelRules(_resources.Text(remodel),_resources.Hash(remodel),isClient110:isClient110);
        var bonuses=CraftNumbers(CraftField(new GiftResourceScript(amplifyText),"amplification const"));
        if(bonuses.Length<32*4 || bonuses.Length>256*4 || bonuses.Length%4!=0)
            throw new InvalidDataException("Amplification constants require four columns for each supported level");
        var bonusValues=bonuses.Select(v=>checked((ushort)CraftInt(v,ushort.MaxValue))).ToImmutableArray();
        _amplificationPets=ReadAmplificationPets();
        _reinforcementRules=reinforcement;_amplificationRules=amplification;
        _safeReinforcementRules=safeReinforcement;_safeAmplificationRules=safeAmplification;
        _forgeRules=forging;_remodelRules=remodelling;_amplificationBonuses=bonusValues;
    }

    public ImmutableArray<uint> UpgradeResourceItems
    {
        get
        {
            var normal=_reinforcementRules??throw new InvalidOperationException("Craft rules are not prepared");
            var amplify=_amplificationRules!;var forge=_forgeRules!;var remodel=_remodelRules!;
            var remodelItems=new List<uint>();
            foreach(var rows in remodel.Groups.Values)foreach(var item in rows)remodelItems.Add(item.MaterialId);
            foreach(var reward in remodel.BreakRewards.Values)remodelItems.Add(reward.ItemId);
            var safeItems=new List<uint>();
            void AddSafe(SafeUpgradeRules? safe)
            {
                if(safe is null)return;
                foreach(var row in safe.Rows.Values)safeItems.Add(row.MaterialId);
                if(safe.ReplaceMaterialId!=0)safeItems.Add(safe.ReplaceMaterialId);
            }
            AddSafe(_safeReinforcementRules);AddSafe(_safeAmplificationRules);
            return normal.Rows.Select(r=>r.MaterialId).Concat(amplify.Rows.Select(r=>r.MaterialId))
                .Concat(forge.ByGrade.Values.Select(r=>r.ItemId)).Concat(forge.ByMinimumLevel.Values.Select(r=>r.ItemId))
                .Concat(remodelItems).Concat(safeItems)
                .Append(normal.BonusId).Append(amplify.BonusId).Where(id=>id!=0).Distinct().Order().ToImmutableArray();
        }
    }

    public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
    {
        if(method==LocalEquipmentCraftMethod.Remodel)
            return (_remodelRules??throw new InvalidOperationException("Craft rules are not prepared")).Quote(equipment,currentLevel);
        if(method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify))
            throw new InvalidDataException("Unsupported equipment upgrade method");
        var normal=_reinforcementRules??throw new InvalidOperationException("Craft rules are not prepared");
        var rules=method==LocalEquipmentCraftMethod.Amplify?_amplificationRules!:normal;
        var quote=rules.Quote(equipment,currentLevel);
        if(method==LocalEquipmentCraftMethod.Amplify)
        {
            var rewards=quote.DestroyRewards.ToBuilder();
            foreach(var reward in normal.DestroyRewards(equipment,currentLevel+1))
                rewards[reward.Key]=checked(rewards.GetValueOrDefault(reward.Key)+reward.Value);
            quote=quote with{DestroyRewards=rewards.ToImmutable(),ResourceHash=CraftHash(rules.ResourceHash,normal.ResourceHash)};
        }
        return quote;
    }

    public LocalEquipmentCraftQuote QuoteSafeUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
    {
        var rules=method switch
        {
            LocalEquipmentCraftMethod.Reinforce=>_safeReinforcementRules,
            LocalEquipmentCraftMethod.Amplify=>_safeAmplificationRules,
            _=>throw new InvalidDataException("Safe equipment upgrade only supports reinforce or amplify")
        };
        if(rules is null)throw new InvalidDataException("Safe equipment upgrade rules are unavailable");
        return rules.Quote(equipment,currentLevel);
    }

    public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel)
        =>(_forgeRules??throw new InvalidOperationException("Craft rules are not prepared")).Quote(equipment,currentLevel);

    // The core's AmplificationValue remains its original identified base value.
    // The extra stat supplied by the upgrade level is a separate resource value.
    public ushort AmplificationBonus(byte level,byte amplificationType)
    {
        if(level>31 || amplificationType is <1 or >4 || _amplificationBonuses.Length<32*4)
            throw new InvalidDataException("Unsupported amplification bonus level or attribute");
        return _amplificationBonuses[level*4+amplificationType-1];
    }

    public int UpgradeNoticeLevel(LocalEquipmentCraftMethod method)=>method switch
    {
        LocalEquipmentCraftMethod.Reinforce=>(_reinforcementRules??throw new InvalidOperationException("Craft rules are not prepared")).NoticeLevel,
        LocalEquipmentCraftMethod.Amplify=>(_amplificationRules??throw new InvalidOperationException("Craft rules are not prepared")).NoticeLevel,
        LocalEquipmentCraftMethod.Remodel=>(_remodelRules??throw new InvalidOperationException("Craft rules are not prepared")).NoticeLevel,
        _=>throw new InvalidDataException("Unsupported upgrade notice method")
    };

    internal sealed record UpgradeRow(int WeaponFailure,int OtherFailure,int WeaponPenalty,int WeaponLoss,
        int OtherPenalty,int OtherLoss,uint MaterialId,uint MaterialCount);

    internal sealed record UpgradeRules(ImmutableArray<UpgradeRow> Rows,ImmutableArray<float> Type,
        ImmutableArray<float> Rarity,ImmutableArray<float> Rarity100,ImmutableArray<float> Cost,ImmutableArray<float> Cost100,
        ImmutableDictionary<int,(float Weapon,float Other)> LevelCost,ImmutableDictionary<int,int> DestroyLevels,
        uint BonusId,int BonusLevel,int MinimumGrade,ImmutableDictionary<int,float> BonusWeight,
        ImmutableDictionary<int,int> GradeCorrection,int NoticeLevel,string ResourceHash,int MaximumEquipmentLevel=100)
    {
        internal LocalEquipmentCraftQuote Quote(LocalEquipmentCraftEquipmentDefinition equipment,int currentLevel)
        {
            CraftEquipment(equipment,currentLevel,MaximumEquipmentLevel);
            if(currentLevel>=Rows.Length)throw new InvalidDataException("Equipment upgrade row is unavailable");
            var row=Rows[currentLevel];bool weapon=equipment.TargetEquipmentSlot==12;
            int penalty=weapon?row.WeaponPenalty:row.OtherPenalty;
            if(DestroyLevels.TryGetValue(equipment.Rarity,out int destroyLevel) && currentLevel>=destroyLevel)penalty=3;
            int typeIndex=equipment.TargetEquipmentSlot==24?0:
                equipment.TargetEquipmentSlot-(equipment.TargetEquipmentSlot>24?13:12);
            bool level100=equipment.MinimumLevel>=96;
            var cost=level100?Cost100:Cost;int costIndex=level100?equipment.MinimumLevel-96:equipment.Grade;
            if((uint)costIndex>=cost.Length || (uint)typeIndex>=Type.Length)
                throw new InvalidDataException("Equipment upgrade price row is unavailable");
            // Native100 rounds after each float32 multiplication, rather than after one double product.
            int gold=CraftRound(cost[costIndex]*Type[typeIndex]);
            var rarityWeights=level100?Rarity100:Rarity;
            if((uint)equipment.Rarity>=rarityWeights.Length)throw new InvalidDataException("Equipment rarity weight is unavailable");
            gold=CraftRound(gold*rarityWeights[equipment.Rarity]);
            if(LevelCost.TryGetValue(Math.Min(currentLevel,18),out var weight))gold=CraftRound(gold*(weapon?weight.Weapon:weight.Other));
            return new(gold,row.MaterialId,row.MaterialCount,weapon?row.WeaponFailure:row.OtherFailure,
                penalty,weapon?row.WeaponLoss:row.OtherLoss,DestroyRewards(equipment,currentLevel+1)){ResourceHash=ResourceHash};
        }

        internal ImmutableDictionary<uint,uint> DestroyRewards(LocalEquipmentCraftEquipmentDefinition equipment,int attemptedLevel)
        {
            if(BonusId==0 || attemptedLevel<=BonusLevel || equipment.Grade-GradeCorrection.GetValueOrDefault(equipment.Rarity)<MinimumGrade ||
                !BonusWeight.TryGetValue(equipment.Rarity,out float weight))return ImmutableDictionary<uint,uint>.Empty;
            float value=(attemptedLevel-BonusLevel)*(attemptedLevel-BonusLevel)*weight;
            if(!float.IsFinite(value) || value<0 || value>=int.MaxValue)throw new InvalidDataException("Equipment destruction reward overflows");
            uint count=(uint)value;
            return count==0?ImmutableDictionary<uint,uint>.Empty:ImmutableDictionary<uint,uint>.Empty.Add(BonusId,count);
        }
    }

    internal sealed record SafeUpgradeRow(int Level,bool IsWeapon,int FailureWeight,int BonusStep,uint MaterialId,uint MaterialCount,long Gold);
    internal sealed record SafeUpgradeRules(int MinimumEquipmentLevel,ImmutableHashSet<int> UsableRarities,
        ImmutableDictionary<(int Level,bool IsWeapon),SafeUpgradeRow> Rows,uint ReplaceMaterialId,string ResourceHash,int MaximumEquipmentLevel=110)
    {
        internal LocalEquipmentCraftQuote Quote(LocalEquipmentCraftEquipmentDefinition equipment,int currentLevel)
        {
            CraftEquipment(equipment,currentLevel,MaximumEquipmentLevel);
            if(equipment.MinimumLevel<MinimumEquipmentLevel || !UsableRarities.Contains(equipment.Rarity))
                throw new InvalidDataException("Equipment is not eligible for safe upgrade");
            bool isWeapon=equipment.TargetEquipmentSlot==12;
            if(!Rows.TryGetValue((currentLevel,isWeapon),out var row) && !Rows.TryGetValue((currentLevel,true),out row))
                throw new InvalidDataException("Safe equipment upgrade stage is unavailable");
            return new(row.Gold,row.MaterialId,row.MaterialCount,row.FailureWeight,1,0,ImmutableDictionary<uint,uint>.Empty)
            {
                ResourceHash=ResourceHash,
                ReplaceMaterialId=ReplaceMaterialId,
                SafeBonusStep=row.BonusStep
            };
        }
    }

    internal static SafeUpgradeRules? ParseSafeUpgradeRules(string text,string resourceHash)
    {
        // Note: native 110CN etc/amplifyupgrade.etc contains a typo in the closing tag ("[/safe upgr\t\tde]"),
        // so match the [safe upgrade] body robustly up to any closing [/safe upgr...] or next top-level tag.
        var bodyMatch=Regex.Match(text,@"(?ims)^\[safe upgrade\]\s*(.*?)(?=^\[/safe\s+upgr|^\[safe upgrade replace item\]|\z)");
        if(!bodyMatch.Success)return null;
        var tokens=CraftTokens(bodyMatch.Groups[1].Value);
        if(tokens.Length==0 || tokens.Length%8!=0)
            throw new InvalidDataException("Safe upgrade table requires 8-operand rows");
        var rows=ImmutableDictionary.CreateBuilder<(int Level,bool IsWeapon),SafeUpgradeRow>();
        for(int at=0;at<tokens.Length;at+=8)
        {
            int level=CraftInt(tokens[at],31);
            bool isWeapon=CraftInt(tokens[at+1],1)==1;
            int failWeight=CraftInt(tokens[at+2],100000);
            int bonusStep=CraftInt(tokens[at+3],100000);
            _=CraftInt(tokens[at+4],10);
            uint materialId=(uint)CraftInt(tokens[at+5],int.MaxValue);
            uint materialCount=(uint)CraftInt(tokens[at+6],int.MaxValue);
            long gold=CraftInt(tokens[at+7],int.MaxValue);
            if(materialId==0 || materialCount==0)
                throw new InvalidDataException("Safe upgrade material is absent");
            rows[(level,isWeapon)]=new(level,isWeapon,failWeight,bonusStep,materialId,materialCount,gold);
        }
        int minLevel=100;
        var usableRarities=ImmutableHashSet.CreateBuilder<int>();
        var condMatch=Regex.Match(text,@"(?ims)^\[safe upgrade item condition\]\s*(.*?)(?=^\[/safe upgrade item condition\]|\z)");
        if(condMatch.Success)
        {
            string condBody=condMatch.Groups[1].Value;
            var lvMatch=Regex.Match(condBody,@"(?ims)^\[level\]\s*(\d+)");
            if(lvMatch.Success)minLevel=CraftInt(lvMatch.Groups[1].Value,110);
            var rarMatch=Regex.Match(condBody,@"(?ims)^\[usable rarity\]\s*(.*?)(?=^\[/usable rarity\]|\z)");
            if(rarMatch.Success)
            {
                foreach(string tok in CraftTokens(rarMatch.Groups[1].Value))
                {
                    int r=Array.IndexOf(CraftRarities,tok.Trim('`'));
                    if(r>=0)usableRarities.Add(r);
                }
            }
        }
        if(usableRarities.Count==0)
        {
            usableRarities.Add(3);usableRarities.Add(4);usableRarities.Add(6);usableRarities.Add(7);
        }
        uint replaceId=0;
        var repMatch=Regex.Match(text,@"(?ims)^\[safe upgrade replace item\]\s*(\d+)");
        if(repMatch.Success)replaceId=(uint)CraftInt(repMatch.Groups[1].Value,int.MaxValue);
        return new(minLevel,usableRarities.ToImmutable(),rows.ToImmutable(),replaceId,resourceHash,110);
    }

    internal sealed record ForgeStage(int DungeonValue,int PvpValue,int SuccessWeight,float MaterialWeight);
    internal sealed record ForgeRules(int MaximumLevel,ImmutableArray<ForgeStage> Stages,
        ImmutableDictionary<int,(uint ItemId,uint BaseCount)> ByGrade,ImmutableDictionary<int,(uint ItemId,uint BaseCount)> ByMinimumLevel,
        ImmutableArray<float> Rarity,ImmutableArray<float> Rarity100,string ResourceHash,int MaximumEquipmentLevel=100)
    {
        internal LocalEquipmentCraftQuote Quote(LocalEquipmentCraftEquipmentDefinition equipment,int currentLevel)
        {
            CraftEquipment(equipment,currentLevel,MaximumEquipmentLevel);
            int maxGrade=MaximumEquipmentLevel>100?120:108;
            if(equipment.TargetEquipmentSlot!=12 || equipment.Grade>=maxGrade || currentLevel>=MaximumLevel)
                throw new InvalidDataException("Unsupported forging equipment or maximum level");
            bool level100=equipment.MinimumLevel>=96;
            if(!(level100?ByMinimumLevel:ByGrade).TryGetValue(level100?equipment.MinimumLevel:equipment.Grade,out var material))
                throw new InvalidDataException("Equipment forging material row is unavailable");
            var stage=Stages[currentLevel];
            var rarityWeights=level100?Rarity100:Rarity;
            if((uint)equipment.Rarity>=rarityWeights.Length)throw new InvalidDataException("Equipment rarity weight is unavailable");
            float factor=rarityWeights[equipment.Rarity]*stage.MaterialWeight+0.0000001f;
            float count=material.BaseCount*factor;
            if(!float.IsFinite(count) || count<0 || count>=int.MaxValue)throw new InvalidDataException("Forging material cost overflows");
            return new(0,material.ItemId,Math.Max(1u,(uint)count),checked((10000-stage.SuccessWeight)*10),1,0,
                ImmutableDictionary<uint,uint>.Empty){ResourceHash=ResourceHash};
        }
    }

    internal static UpgradeRules ParseUpgradeRules(string text,string tableName,string resourceHash,bool levelCostOptional=false,bool isClient110=false)
    {
        var script=CraftScript(text);
        var tables=script.Fields.Where(f=>f.Name=="table type").Select(f=>CraftTokens(f.Value))
            .Where(t=>t.Length>0 && t[0]=="`"+tableName+"`").ToArray();
        if(tables.Length!=1 || tables[0].Length<25 || (tables[0].Length-1)%24!=0 || (tables[0].Length-1)/24>255)
            throw new InvalidDataException("Equipment upgrade table requires one named table with 24 operands per row");
        string[] values=tables[0];var rows=ImmutableArray.CreateBuilder<UpgradeRow>((values.Length-1)/24);
        for(int at=1;at<values.Length;at+=24)
        {
            for(int j=0;j<24;j++)CraftFloat(values[at+j]);
            int failure=CraftInt(values[at+8],100000),otherFailure=CraftInt(values[at+9],100000);
            int penalty=CraftInt(values[at+10],3),loss=CraftInt(values[at+11],31);
            int otherPenalty=CraftInt(values[at+12],3),otherLoss=CraftInt(values[at+13],31);
            if(penalty<1 || otherPenalty<1)throw new InvalidDataException("Equipment upgrade penalty is unsupported");
            uint material=(uint)CraftInt(values[at+14],int.MaxValue),count=(uint)CraftInt(values[at+15],int.MaxValue);
            if(material==0)throw new InvalidDataException("Equipment upgrade material is absent");
            rows.Add(new(failure,otherFailure,penalty,loss,otherPenalty,otherLoss,material,count));
        }
        var levelCost=ImmutableDictionary.CreateBuilder<int,(float Weapon,float Other)>();
        var costs=CraftTokens(CraftField(script,"cost weight by upgrade level",levelCostOptional));
        if(isClient110&&costs.Length>0&&costs.Length%5==0)
        {
            for(int at=0;at<costs.Length;at+=5)
            {
                CraftFloat(costs[at+3]);CraftFloat(costs[at+4]);
                if(!levelCost.TryAdd(CraftInt(costs[at],31),(CraftFloat(costs[at+1]),CraftFloat(costs[at+2]))))
                    throw new InvalidDataException("Duplicate equipment upgrade cost level");
            }
        }
        else
        {
            if(costs.Length%3!=0)throw new InvalidDataException("Equipment level cost weights require triples");
            for(int at=0;at<costs.Length;at+=3)
                if(!levelCost.TryAdd(CraftInt(costs[at],31),(CraftFloat(costs[at+1]),CraftFloat(costs[at+2]))))
                    throw new InvalidDataException("Duplicate equipment upgrade cost level");
        }
        int notice=CraftScalar(script,"notice",31);
        var cost100=isClient110?CraftFloatArray(script,"cost 100lv",null):CraftFloatArray(script,"cost 100lv",5);
        return new(rows.MoveToImmutable(),CraftFloatArray(script,"type",13),CraftRarityWeights(script,"cost weights by rarity",isClient110),
            CraftRarityWeights(script,"cost weights by rarity 100lv",isClient110),CraftFloatArray(script,"cost",null),cost100,
            levelCost.ToImmutable(),CraftNamedInts(script,"destroy level by rarity"),
            (uint)CraftScalar(script,"disjoint bonus item",int.MaxValue),CraftScalar(script,"upgrade const for bonus item count",255),
            CraftScalar(script,"equip level const",512),CraftNamedFloats(script,"upgrade failed bonus weight by rarity"),
            CraftNamedInts(script,"correction grade by rarity"),notice,resourceHash,isClient110?110:100);
    }

    internal static ForgeRules ParseForgeRules(string text,string resourceHash,bool isClient110=false)
    {
        var script=CraftScript(text);int maximum=CraftScalar(script,"separate upgrade max",8);
        CraftScalar(script,"level",255);var values=CraftTokens(CraftField(script,"table"));
        if(maximum<1 || values.Length==0 || values.Length%4!=0 || values.Length/4<maximum || values.Length/4>255)
            throw new InvalidDataException("Invalid forging table dimensions");
        var stages=ImmutableArray.CreateBuilder<ForgeStage>(values.Length/4);
        for(int at=0;at<values.Length;at+=4)
        {
            float weight=CraftFloat(values[at+3]);if(weight<=0)throw new InvalidDataException("Forging material weight must be positive");
            stages.Add(new(CraftInt(values[at],int.MaxValue),CraftInt(values[at+1],int.MaxValue),CraftInt(values[at+2],10000),weight));
        }
        return new(maximum,stages.MoveToImmutable(),CraftMaterials(script,"item weights by grade"),CraftMaterials(script,"item weights by grade 100lv"),
            CraftRarityWeights(script,"item weights by rarity",isClient110),CraftRarityWeights(script,"item weights by rarity 100lv",isClient110),resourceHash,isClient110?110:100);
    }

    private static void CraftEquipment(LocalEquipmentCraftEquipmentDefinition equipment,int level,int maximumEquipmentLevel=100)
    {
        int maximumRarity=maximumEquipmentLevel>100?8:7;
        if(equipment is null || equipment.TemplateId==0 || string.IsNullOrWhiteSpace(equipment.ResourceHash) ||
            equipment.TargetEquipmentSlot is <12 or >25 or 13 || equipment.MinimumLevel is <1 || equipment.MinimumLevel>maximumEquipmentLevel || equipment.Grade is <0 or >255 ||
            equipment.Rarity is <0 || equipment.Rarity>maximumRarity || level is <0 or >30)
            throw new InvalidDataException("Unsupported equipment crafting definition or level");
    }

    private static readonly string[] CraftRarities=["common","uncommon","rare","unique","epic","chronicle","legendary","mythology","primeval"];
    private static GiftResourceScript CraftScript(string text)
    {
        if(text.Length>1024*1024)throw new InvalidDataException("Equipment crafting text exceeds parsing budget");
        return new(text);
    }
    private static string CraftField(GiftResourceScript script,string tag,bool optional=false)
    {
        var fields=script.Fields.Where(f=>f.Name==tag).ToArray();
        return fields.Length switch{1=>fields[0].Value,0 when optional=>"",_=>throw new InvalidDataException("Missing or duplicate equipment crafting field: "+tag)};
    }
    private static string[] CraftTokens(string value)
    {
        var matches=Regex.Matches(value,@"`[^`]*`|[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int at=0;var result=new string[matches.Count];
        for(int i=0;i<matches.Count;i++)
        {
            var match=matches[i];if(i>0 && match.Index==at || !value.AsSpan(at,match.Index-at).Trim().IsEmpty)throw new InvalidDataException("Malformed equipment crafting operand");
            result[i]=match.Value;at=match.Index+match.Length;
        }
        if(!value.AsSpan(at).Trim().IsEmpty)throw new InvalidDataException("Malformed equipment crafting operand tail");
        return result;
    }
    private static string[] CraftNumbers(string value)
    {
        var tokens=CraftTokens(value);foreach(string token in tokens)CraftFloat(token);return tokens;
    }
    private static int CraftInt(string value,int maximum)
        =>int.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int number) && number>=0 && number<=maximum
            ?number:throw new InvalidDataException("Equipment crafting integer is out of range");
    private static float CraftFloat(string value)
        =>float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float number) && float.IsFinite(number) && number>=0
            ?number:throw new InvalidDataException("Equipment crafting number is out of range");
    private static int CraftScalar(GiftResourceScript script,string tag,int maximum)
    {
        var values=CraftTokens(CraftField(script,tag));
        return values.Length==1?CraftInt(values[0],maximum):throw new InvalidDataException("Equipment crafting scalar requires one operand: "+tag);
    }
    private static ImmutableArray<float> CraftFloatArray(GiftResourceScript script,string tag,int? length)
    {
        var values=CraftNumbers(CraftField(script,tag));
        if(values.Length==0 || values.Length>4096 || length is {} expected && values.Length!=expected)
            throw new InvalidDataException("Invalid equipment crafting array length: "+tag);
        return values.Select(CraftFloat).ToImmutableArray();
    }
    private static ImmutableArray<float> CraftRarityWeights(GiftResourceScript script,string tag,bool isClient110)
    {
        var values=CraftNumbers(CraftField(script,tag));
        if(!(values.Length==8 || isClient110 && values.Length==9))
            throw new InvalidDataException("Invalid equipment crafting array length: "+tag);
        return values.Select(CraftFloat).ToImmutableArray();
    }
    private static ImmutableDictionary<int,float> CraftNamedFloats(GiftResourceScript script,string tag)
    {
        var values=CraftTokens(CraftField(script,tag));if(values.Length%2!=0)throw new InvalidDataException("Equipment rarity weights require pairs");
        var result=ImmutableDictionary.CreateBuilder<int,float>();
        for(int at=0;at<values.Length;at+=2)
        {
            int rarity=Array.IndexOf(CraftRarities,values[at].Trim('`'));
            if(rarity<0 || values[at]!="`"+CraftRarities[rarity]+"`" || !result.TryAdd(rarity,CraftFloat(values[at+1])))
                throw new InvalidDataException("Unknown or duplicate equipment crafting rarity");
        }
        return result.ToImmutable();
    }
    private static ImmutableDictionary<int,int> CraftNamedInts(GiftResourceScript script,string tag)
    {
        var values=CraftTokens(CraftField(script,tag));if(values.Length%2!=0)throw new InvalidDataException("Equipment rarity values require pairs");
        var result=ImmutableDictionary.CreateBuilder<int,int>();
        for(int at=0;at<values.Length;at+=2)
        {
            int rarity=Array.IndexOf(CraftRarities,values[at].Trim('`'));
            if(rarity<0 || values[at]!="`"+CraftRarities[rarity]+"`" || !result.TryAdd(rarity,CraftInt(values[at+1],512)))
                throw new InvalidDataException("Unknown or duplicate equipment crafting rarity");
        }
        return result.ToImmutable();
    }
    private static ImmutableDictionary<int,(uint ItemId,uint BaseCount)> CraftMaterials(GiftResourceScript script,string tag)
    {
        var values=CraftTokens(CraftField(script,tag));if(values.Length==0 || values.Length%3!=0 || values.Length>4096)
            throw new InvalidDataException("Forging materials require bounded integer triples");
        var result=ImmutableDictionary.CreateBuilder<int,(uint ItemId,uint BaseCount)>();
        for(int at=0;at<values.Length;at+=3)
        {
            int grade=CraftInt(values[at],512);uint id=(uint)CraftInt(values[at+1],int.MaxValue),count=(uint)CraftInt(values[at+2],int.MaxValue);
            if(id==0 || !result.TryAdd(grade,(id,count)))throw new InvalidDataException("Missing material or duplicate forging grade");
        }
        return result.ToImmutable();
    }
    private static int CraftRound(float value)
        =>float.IsFinite(value) && value>=0 && value<2147483648f?checked((int)(value+0.5f)):
            throw new InvalidDataException("Equipment upgrade cost overflows");
    private static string CraftHash(params string[] hashes)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",hashes))));
}
