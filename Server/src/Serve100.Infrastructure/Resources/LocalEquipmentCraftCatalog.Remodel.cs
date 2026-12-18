using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    // upgrade_remodel.etc is the remodel (wisdom product) side of the upgrade
    // system. Rows are keyed by the equipment resource's [remodel group].
    internal sealed record RemodelRow(int SuccessWeight,uint MaterialId,uint MaterialCount,
        ImmutableArray<(int Loss,int Weight)> Penalties);

    internal sealed record RemodelRules(ImmutableDictionary<int,ImmutableArray<RemodelRow>> Groups,
        ImmutableDictionary<int,(uint ItemId,uint Count)> BreakRewards,ImmutableArray<float> Type,
        ImmutableArray<float> Rarity,ImmutableArray<float> Rarity100,ImmutableArray<float> Cost,
        ImmutableArray<float> Cost100,ImmutableDictionary<int,(float Weapon,float Other)> LevelCost,
        int NoticeLevel,string ResourceHash,int MaximumEquipmentLevel=100)
    {
        internal LocalEquipmentCraftQuote Quote(LocalEquipmentCraftEquipmentDefinition equipment,int currentLevel)
        {
            CraftEquipment(equipment,currentLevel,MaximumEquipmentLevel);
            if(equipment.RemodelGroup<=0 || !Groups.TryGetValue(equipment.RemodelGroup,out var rows) || currentLevel>=rows.Length)
                throw new InvalidDataException("Equipment remodel row is unavailable");
            var row=rows[currentLevel];bool weapon=equipment.TargetEquipmentSlot==12;
            int typeIndex=equipment.TargetEquipmentSlot==24?0:
                equipment.TargetEquipmentSlot-(equipment.TargetEquipmentSlot>24?13:12);
            bool level100=equipment.MinimumLevel>=96;
            var cost=level100?Cost100:Cost;int costIndex=level100?equipment.MinimumLevel-96:equipment.Grade;
            if((uint)costIndex>=cost.Length || (uint)typeIndex>=Type.Length)
                throw new InvalidDataException("Equipment remodel price row is unavailable");
            int gold=CraftRound(cost[costIndex]*Type[typeIndex]);
            var rarityWeights=level100?Rarity100:Rarity;
            if((uint)equipment.Rarity>=rarityWeights.Length)throw new InvalidDataException("Equipment rarity weight is unavailable");
            gold=CraftRound(gold*rarityWeights[equipment.Rarity]);
            if(LevelCost.TryGetValue(Math.Min(currentLevel,18),out var weight))gold=CraftRound(gold*(weapon?weight.Weapon:weight.Other));
            var rewards=BreakRewards.TryGetValue(equipment.RemodelGroup,out var bonus)
                ?ImmutableDictionary<uint,uint>.Empty.Add(bonus.ItemId,bonus.Count):ImmutableDictionary<uint,uint>.Empty;
            return new(gold,row.MaterialId,row.MaterialCount,row.SuccessWeight,1,0,rewards)
            {
                ResourceHash=ResourceHash,
                RemodelPenalties=row.Penalties
            };
        }
    }

    internal static RemodelRules ParseRemodelRules(string text,string resourceHash,bool isClient110=false)
    {
        var script=CraftScript(text);
        var tables=script.Fields.Where(f=>f.Name=="table for remodel").Select(f=>CraftTokens(f.Value)).ToArray();
        if(tables.Length is <1 or >8)throw new InvalidDataException("Equipment remodel table is unavailable");
        var groups=ImmutableDictionary.CreateBuilder<int,ImmutableArray<RemodelRow>>();
        foreach(var values in tables)
        {
            if(values.Length<5)throw new InvalidDataException("Equipment remodel rows require a group key and operands");
            int group=CraftInt(values[0],255);
            if(group==0 || groups.ContainsKey(group))throw new InvalidDataException("Equipment remodel group is invalid");
            var rows=ImmutableArray.CreateBuilder<RemodelRow>();
            for(int at=1;at<values.Length;)
            {
                if(values.Length-at<4)throw new InvalidDataException("Equipment remodel row is truncated");
                int success=CraftInt(values[at],100000);
                uint material=(uint)CraftInt(values[at+1],int.MaxValue),count=(uint)CraftInt(values[at+2],int.MaxValue);
                int penalties=CraftInt(values[at+3],8);
                if(material==0)throw new InvalidDataException("Equipment remodel material is absent");
                at+=4;
                if(values.Length-at<penalties*2)throw new InvalidDataException("Equipment remodel penalty row is truncated");
                var list=ImmutableArray.CreateBuilder<(int Loss,int Weight)>(penalties);
                long total=0;
                for(int j=0;j<penalties;j++)
                {
                    int loss=RemodelLoss(values[at]),weight=CraftInt(values[at+1],100000);
                    if(weight==0)throw new InvalidDataException("Equipment remodel penalty weight is invalid");
                    list.Add((loss,weight));total+=weight;at+=2;
                }
                if(penalties!=0 && total!=100000)throw new InvalidDataException("Equipment remodel penalty weights are incomplete");
                rows.Add(new(success,material,count,list.MoveToImmutable()));
                if(rows.Count>127)throw new InvalidDataException("Equipment remodel table has too many rows");
            }
            groups.Add(group,rows.ToImmutable());
        }
        var rewards=ImmutableDictionary.CreateBuilder<int,(uint ItemId,uint Count)>();
        foreach(Match block in Regex.Matches(text,@"\[remodel group\](.*?)\[/remodel group\]",RegexOptions.Singleline,TimeSpan.FromSeconds(1)))
        {
            var key=Regex.Match(block.Groups[1].Value,@"\[group key index\]\s*(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            var bonus=Regex.Match(block.Groups[1].Value,@"\[item break bonus\]\s*(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!key.Success || !bonus.Success)continue;
            if(!int.TryParse(key.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int group) || !groups.ContainsKey(group))
                throw new InvalidDataException("Equipment remodel group info is invalid");
            uint id=uint.Parse(bonus.Groups[1].Value,CultureInfo.InvariantCulture),count=uint.Parse(bonus.Groups[2].Value,CultureInfo.InvariantCulture);
            if(id==0 || count==0)continue;
            if(!rewards.TryAdd(group,(id,count)))throw new InvalidDataException("Duplicate equipment remodel break reward");
        }
        var cost100=isClient110?CraftFloatArray(script,"cost 100lv",null).Take(5).ToImmutableArray():CraftFloatArray(script,"cost 100lv",5);
        return new(groups.ToImmutable(),rewards.ToImmutable(),CraftFloatArray(script,"type",13),
            CraftRarityWeights(script,"cost weights by rarity",isClient110),CraftRarityWeights(script,"cost weights by rarity 100lv",isClient110),
            CraftFloatArray(script,"cost",null),cost100,
            RemodelLevelCost(script,isClient110),CraftScalar(script,"notice",31),resourceHash,isClient110?110:100);
    }

    private static ImmutableDictionary<int,(float Weapon,float Other)> RemodelLevelCost(GiftResourceScript script,bool isClient110=false)
    {
        var tokens=CraftTokens(CraftField(script,"cost weight by upgrade level",true));
        var result=ImmutableDictionary.CreateBuilder<int,(float,float)>();
        if(isClient110&&tokens.Length>0&&tokens.Length%5==0)
        {
            foreach(string[] row in tokens.Chunk(5))
            {
                CraftFloat(row[3]);CraftFloat(row[4]);
                if(!result.TryAdd(CraftInt(row[0],31),(CraftFloat(row[1]),CraftFloat(row[2]))))
                    throw new InvalidDataException("Duplicate equipment remodel cost level");
            }
            return result.ToImmutable();
        }
        foreach(string[] triple in tokens.Chunk(3))
        {
            if(triple.Length!=3)throw new InvalidDataException("Equipment remodel cost weights require triples");
            if(!result.TryAdd(CraftInt(triple[0],31),(CraftFloat(triple[1]),CraftFloat(triple[2]))))
                throw new InvalidDataException("Duplicate equipment remodel cost level");
        }
        return result.ToImmutable();
    }

    private static int RemodelLoss(string value)
        =>int.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int number) && number is >= -1 and <= 31
            ?number:throw new InvalidDataException("Equipment remodel loss is out of range");
}
