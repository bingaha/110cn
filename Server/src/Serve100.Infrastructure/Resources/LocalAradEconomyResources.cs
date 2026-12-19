using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalAradEconomyResources
{
    public static LocalAradEconomyCatalog Read(PvfResourceProvider provider)
    {
        string Read(string name)=>provider.ReadText("aradadventure/"+name,1024*1024);
        bool client110=provider.BudgetPolicy.IsClient110;
        string source=Read("aradadvinfo.evt");
        string mercenary=CommerceResourceTexts.Block(source,"mercenary");
        uint[] Field(string text,string key)=>CommerceResourceTexts.Block(text,key).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(value=>uint.Parse(value,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        uint One(string text,string key)=>Field(text,key).Single();
        string experience=Read("etc/exp_table.etc");
        string[] tags=client110?["one star","two star","three star","special","super special","adventure"]
            :["one star","two star","three star","special","adventure"];
        int gradeCount=tags.Length-1;
        var tables=tags.Select(tag=>Field(experience,tag).ToImmutableArray()).ToImmutableArray();
        if(tables.Any(table=>table.Length!=49||table[0]==0||!table.SequenceEqual(table.Distinct().Order())))throw new InvalidDataException("Invalid Arad experience thresholds");
        var weights=Field(mercenary,"grade rate").Select(value=>checked((int)value)).ToImmutableArray();
        var duplicates=Field(mercenary,"duplicate to grow capsule").ToImmutableArray();
        if(weights.Length!=gradeCount||weights.Sum()<=0||duplicates.Length!=gradeCount||duplicates.Contains(0u))throw new InvalidDataException("Invalid Arad recruitment weights or duplicate awards");

        var choices=Regex.Matches(CommerceResourceTexts.Block(mercenary,"pick info"),@"`([^`]+)`\s+(\d+)\s+(\d+)")
            .ToDictionary(row=>row.Groups[1].Value,row=>(Count:int.Parse(row.Groups[2].Value),Cost:int.Parse(row.Groups[3].Value)));
        var costs=Regex.Matches(CommerceResourceTexts.Block(mercenary,"pick item"),@"`([^`]+)`\s+(\d+)\s+\d+").ToLookup(row=>row.Groups[1].Value,row=>uint.Parse(row.Groups[2].Value));
        var ordered=new[]{"ruby_1","ruby_10","gold_10"}.Select(key=>new LocalAradRecruitChoice(choices[key].Count,choices[key].Cost,[..costs[key]])).ToImmutableArray();
        if(ordered.Any(c=>c.Results is <1 or >100||c.Cost<=0||c.Items.IsEmpty))throw new InvalidDataException("Invalid Arad recruitment choices");

        var normal=new List<LocalAradRecruitCandidate>();var special=new List<LocalAradRecruitCandidate>();
        foreach(Match row in Regex.Matches(Read("activescript.lst"),@"(\d+)\s+`([^`]+)`"))
        {
            string path=row.Groups[2].Value.Replace('\\','/').ToLowerInvariant();
            if(path.StartsWith("aradadventure/",StringComparison.Ordinal))path=path["aradadventure/".Length..];
            bool isSpecial=path.StartsWith("activeobject/character/special/",StringComparison.Ordinal);
            if(!isSpecial&&!path.StartsWith("activeobject/character/normal/",StringComparison.Ordinal))continue;
            uint id=uint.Parse(row.Groups[1].Value);
            if((id>=100)!=isSpecial||path.Contains("..",StringComparison.Ordinal)||!path.EndsWith(".evt",StringComparison.Ordinal))throw new InvalidDataException("Invalid Arad recruit candidate path");
            var job=Field(Read(path),"grow type");
            if(job.Length!=2)throw new InvalidDataException("Missing Arad profession");
            (isSpecial?special:normal).Add(new(id,checked((byte)job[0]),checked((byte)job[1])));
        }
        var normalJobs=normal.Select(m=>(m.Job,m.Grow)).ToHashSet();
        if(normal.Count==0||normal.Count!=normalJobs.Count||special.Count!=normal.Count||!normalJobs.SetEquals(special.Select(m=>(m.Job,m.Grow))))
            throw new InvalidDataException("Arad recruitment pools are incomplete");
        var rewards=Field(source,"level reward").Chunk(gradeCount+2).Select(row=>row.Length==gradeCount+2
            ?new LocalAradLevelReward(row[0],[..row.Skip(1)]):throw new InvalidDataException("Incomplete Arad level reward")).ToImmutableArray();
        if(rewards.IsEmpty||!rewards.Select(r=>r.Level).SequenceEqual(rewards.Select(r=>r.Level).Distinct().Order()))throw new InvalidDataException("Invalid Arad reward thresholds");
        string capsules=CommerceResourceTexts.Block(source,"grow capsule");
        var tutorialReward=LocalGameplayResourceText.Integers(CommerceResourceTexts.Block(
            CommerceResourceTexts.Block(source,"tutorial"),"reward item"));
        if(tutorialReward.Length!=0&&(tutorialReward.Length!=2||tutorialReward[0]<=0||tutorialReward[1]<=0))
            throw new InvalidDataException("Invalid Arad tutorial reward");
        return new(tables,weights,duplicates,[..normal.OrderBy(m=>m.Resource)],[..special.OrderBy(m=>m.Resource)],ordered,
            One(mercenary,"weekly gold pick count"),One(capsules,"max stackable"),One(capsules,"exp"),rewards)
        {
            TutorialRewardItem=tutorialReward.Length==2?checked((uint)tutorialReward[0]):0,
            TutorialRewardCount=tutorialReward.Length==2?checked((uint)tutorialReward[1]):0
        };
    }
}
