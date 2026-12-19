using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalAdventureEconomyResources
{
    public const string Path="etc/adventurersystem/adventurersystem2018.etc";
    public static LocalAdventureEconomyCatalog Read(PvfResourceProvider pvf)
    {
        var catalog=Parse(pvf.ReadText(Path,1024*1024));
        var info=pvf.ReadText("aradadventure/aradadvinfo.evt",1024*1024);
        var rubies=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(info,"adventure ruby"));
        var resources=new CommerceResourceTexts(pvf);
        var accountRubies=rubies.Select(id=>checked((uint)id)).Where(id=>catalog.Offers.Values.Any(offer=>offer.ItemId==id))
            .Where(id=>LocalGameplayResourceText.Scalar(resources.Text(resources.Resolve("stackable",id)),"stack in account inventory",0)==1);
        return catalog with
        {
            AccountRubies=accountRubies.ToImmutableHashSet(),
            CharacterMaxLevel=pvf.BudgetPolicy.IsClient110?(byte)110:catalog.CharacterMaxLevel
        };
    }
    public static void PrepareProducts(PvfResourceProvider pvf,LocalAdventureEconomyCatalog catalog,LocalPvfItemTemplates items)
    {
        var ids=catalog.Offers.Values.Select(row=>row.ItemId).Distinct().ToArray();
        items.Prepare(ids);
        var resources=new CommerceResourceTexts(pvf);
        var products=new List<LocalItemTemplate>();
        foreach(uint id in ids.Where(id=>items.Get(id) is null))
        {
            string path=resources.Resolve("stackable",id);
            products.Add(ParseShopProduct(id,resources.Text(path),resources.Hash(path),pvf.BudgetPolicy.IsClient110));
        }
        items.RegisterGiftTemplates(products);
    }
    internal static LocalItemTemplate ParseShopProduct(uint id,string text,string hash,bool isClient110)
    {
        if(isClient110)
        {
            var resource=new GiftResourceScript(text);
            if(resource.Section("minimum level")=="-1"&&resource.Section("maximum level")=="110"
                &&resource.Section("attach type")=="`[account]`"&&resource.Section("stackable type")=="`[etc]` 0"
                &&resource.Fields.Any(field=>field is { Name:"fatiguetime monthly delete",Value:"" }))
            {
                var increase=resource.Fields.FirstOrDefault(field=>field.Name=="increase status type");
                var effect=Regex.Match(resource.Section("increase status type"),@"\A`\[honorExpUp\]`\s+([0-9]+)\z");
                if(increase is not null&&effect.Success
                    &&uint.TryParse(effect.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint exp)&&exp>0
                    &&resource.Fields.Count(field=>field.Name=="/increase status type")==1
                    &&resource.Fields.Any(field=>field.Name=="/increase status type"&&field.Start==increase.End&&field.Value==""))
                {
                    // The proficiency capsule uses -1 to mark the cap. Only project the
                    // inventory level; the original hash and use-effect metadata stay intact.
                    var level=resource.Fields.Single(field=>field.Name=="minimum level");
                    string definition=text.Replace("\r","");
                    text=definition[..level.Start]+"[minimum level]\n110\n"+definition[level.End..];
                }
            }
        }
        return LocalPvfGiftItemTemplates.Parse(id,false,text,hash,shopProductSource:true);
    }

    public static LocalAdventureEconomyCatalog Parse(string text)
    {
        static int Number(string source,string tag)
        {
            var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(source,tag));
            return values.Length==1&&values[0]>=0?values[0]:throw new InvalidDataException("Invalid adventure scalar "+tag);
        }
        var thresholds=ImmutableDictionary.CreateBuilder<int,ulong>();
        var rows=LocalGameplayResourceText.Section(text,"adventure exp table").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(rows.Length%2!=0)throw new InvalidDataException("Incomplete adventure EXP table");
        for(int i=0;i<rows.Length;i+=2)
        {
            int level=int.Parse(rows[i],CultureInfo.InvariantCulture);
            ulong threshold=ulong.Parse(rows[i+1].Trim('`'),CultureInfo.InvariantCulture);
            if(level!=i/2+1||(level==1)!=(threshold==0))throw new InvalidDataException("Invalid adventure experience table");
            thresholds.Add(level,threshold);
        }
        var shops=ImmutableDictionary.CreateBuilder<byte,LocalAdventureShop>();
        var offers=ImmutableDictionary.CreateBuilder<(byte,uint),LocalAdventureOffer>();
        uint exchange=0;
        foreach(string block in LocalGameplayResourceText.Blocks(text,"shop"))
        {
            byte category=checked((byte)Number(block,"index"));
            var limit=(uint)Number(block,"max shop point");
            shops.Add(category,new(limit,LocalGameplayResourceText.Blocks(block,"reset point").Length==1));
            if(category==0)
            {
                var points=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(block,"exp to get shop point"));
                if(points.Length!=2||points[0]<=0||points[1]!=1)throw new InvalidDataException("Invalid brave crystal exchange");
                exchange=checked((uint)points[0]);
            }
            var products=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(block,"adventurer shop purchase info"));
            if(products.Length%5!=0)throw new InvalidDataException("Incomplete adventure shop offer");
            for(int i=0;i<products.Length;i+=5)
            {
                if(products[i]<=0||products[i+1]<1||products[i+2]<=0||products[i+3]<=0||products[i+4]!=3)
                    throw new InvalidDataException("Unsupported adventure shop offer or restriction");
                uint id=(uint)products[i];
                offers.Add((category,id),new(category,id,products[i+1],(uint)products[i+2],(uint)products[i+3]));
            }
        }
        int max=Number(text,"max adventure level");
        decimal rate=decimal.Parse(LocalGameplayResourceText.Section(text,"adventure exp rate").Trim(),CultureInfo.InvariantCulture);
        string[] capsuleTags=["capsule need minimum exp","capsule max exp","capsule max count","capsule limit level min","capsule limit level max","capsule give exp"];
        bool capsule=capsuleTags.Any(tag=>LocalGameplayResourceText.Section(text,tag).Length!=0);
        uint minimumCharge=1,fullCharge=0,capsuleCount=0,capsuleExperience=0;
        byte minimumCharacterLevel=1,maximumCharacterLevel=checked((byte)Math.Min(byte.MaxValue,Math.Max(max,LocalProgressionRules.MaximumLevel)));
        if(capsule)
        {
            minimumCharge=(uint)Number(text,"capsule need minimum exp");
            fullCharge=(uint)Number(text,"capsule max exp");
            capsuleCount=(uint)Number(text,"capsule max count");
            minimumCharacterLevel=checked((byte)Number(text,"capsule limit level min"));
            maximumCharacterLevel=checked((byte)Number(text,"capsule limit level max"));
            capsuleExperience=(uint)Number(text,"capsule give exp");
        }
        var result=new LocalAdventureEconomyCatalog(max,thresholds.ToImmutable(),rate,minimumCharge,fullCharge,capsuleCount,
            minimumCharacterLevel,maximumCharacterLevel,capsuleExperience,exchange,shops.ToImmutable(),offers.ToImmutable());
        if(max<1||!thresholds.ContainsKey(max+1)||rate<0||rate>1||exchange==0||!shops.ContainsKey(0)||result.MinimumCharge==0
            ||capsule&&(result.FullCharge<result.MinimumCharge||result.FullCharge%result.MinimumCharge!=0||result.CapsuleCount==0
                ||result.CapsuleExperience==0)||result.MinimumCharacterLevel<1||result.MaximumCharacterLevel<result.MinimumCharacterLevel)
            throw new InvalidDataException("Incomplete adventure progression resources");
        byte charMax=result.MaximumCharacterLevel>=LocalProgressionRules.MaximumLevel
            ?(byte)Math.Min(byte.MaxValue,result.MaximumCharacterLevel+1)
            :LocalProgressionRules.MaximumLevel;
        return result with {FourStatsByLevel=ReadFourStats(text,max),CharacterMaxLevel=charMax};
    }

    internal static ImmutableArray<LocalAdventureFourStats> ReadFourStats(string text,int maximumLevel)
    {
        var blocks=LocalGameplayResourceText.Blocks(LocalGameplayResourceText.Section(text,"attribute list"),"attribute");
        if(maximumLevel is <1 or >255||blocks.Length!=maximumLevel)throw new InvalidDataException("Incomplete adventure level attributes");
        var rows=new LocalAdventureFourStats[maximumLevel];
        var levels=new HashSet<int>();
        foreach(string block in blocks)
        {
            int end=block.IndexOfAny(['\r','\n']);
            if(!int.TryParse(end<0?block:block[..end],NumberStyles.Integer,CultureInfo.InvariantCulture,out int level)
                ||level<1||level>maximumLevel||!levels.Add(level))throw new InvalidDataException("Invalid adventure attribute level");
            var stats=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach(string raw in LocalGameplayResourceText.Blocks(block,"stat"))
            {
                var row=Regex.Match(raw,@"\A\s*\d+\s+`([^`]+)`\s+([+-]?\d+(?:\.\d+)?)\s+`[^`]*`\s+[01]\s*\z");
                if(!row.Success)throw new InvalidDataException("Malformed adventure stat row");
                string key=row.Groups[1].Value;
                if(key is not ("str" or "int" or "con" or "wis"))continue;
                if(!decimal.TryParse(row.Groups[2].Value,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out decimal value)
                    ||value<0||value>int.MaxValue||value!=decimal.Truncate(value)||!stats.TryAdd(key,(int)value))
                    throw new InvalidDataException("Invalid adventure four-stat value");
            }
            rows[level-1]=new(stats.GetValueOrDefault("str"),stats.GetValueOrDefault("int"),stats.GetValueOrDefault("con"),stats.GetValueOrDefault("wis"));
        }
        return [..rows];
    }
}
