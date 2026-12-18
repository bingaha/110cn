using Serve100.Game;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static class LocalExpertJobResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Expert job resource levels, durability and automatic recipes are immutable and validated",()=>Run(Job));
        yield return ("Expert job catalog publishes one complete snapshot and excludes disabled or unavailable permissions",()=>Run(Snapshot));
        yield return ("Expert job recipes bind skill, materials and exact output and reject ambiguous fields",()=>Run(Recipe));
    }
    private static Task Run(Action work){work();return Task.CompletedTask;}
    private const string Levels="[expertjob level limit]\n1 20 2 20\n[/expertjob level limit]";
    private const string JobText="[skill]\n193 1\n[/skill]\n[expertness exp]\n20 0 `first` 133 0 `second`\n[/expertness exp]\n[auto learn recipe]\n1 101\n[/auto learn recipe]\n[compound rate]\n-2 100 0 0 -1 100 0 1 0 100 1 2 1 70 2 3 2 50 3 4\n[/compound rate]";
    private const string RecipeText="[stackable type]\n`[recipe]` 0\n[string data]\n`[craftmanship]`\n[/string data]\n[sub type]\n0\n[int data]\n2\n[/int data]\n[input item]\n201 3 202 4\n[/input item]\n[output item]\n301 2\n[/output item]\n[need skill]\n193 1\n[/need skill]";
    private static void Job()
    {
        var job=LocalExpertJobCatalog.ParseJob(2,JobText,Levels);
        var durability=LocalExpertJobCatalog.ParseJob(1,JobText.Replace("193 1","191 1")+"\n[endurance reduce]\n1 3",Levels);Check.Equal((ushort)1,durability.EnchantDurabilityReduction);Check.Equal((byte)3,durability.EnchantDurabilityMinimumLevel);
        var cards=LocalExpertJobCatalog.ParseJob(1,JobText.Replace("193 1","191 1")+"\n[monstercard exp]\n1 100 70 60 50 0 0 0 3 6 2 100 80 60 50 0 90 0 6 9\n[/monstercard exp]",Levels).MonsterCardExperience;
        Check.Equal((byte)70,cards[0].SuccessRates[1]);Check.Equal((byte)90,cards[1].LegendarySuccessPercent);Check.Equal(6u,cards[0].MaximumExperience);
        var newCards=LocalExpertJobCatalog.ParseJob(1,JobText.Replace("193 1","191 1")+"\n[monstercard exp]\n1 100 70 60 50 0 0 0 0 3 6 2 100 80 60 50 0 90 0 0 6 9\n[/monstercard exp]",Levels).MonsterCardExperience;
        Check.Equal((byte)70,newCards[0].SuccessRates[1]);Check.Equal((byte)90,newCards[1].LegendarySuccessPercent);Check.Equal(6u,newCards[0].MaximumExperience);
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(1,JobText.Replace("193 1","191 1")+"\n[monstercard exp]\n1 100 70 60 50 0 0 1 3 6\n[/monstercard exp]",Levels));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(1,JobText.Replace("193 1","191 1")+"\n[monstercard exp]\n1 100 70 60 50 0 0 0 1 3 6\n[/monstercard exp]",Levels));
        const string giveUp="\n[clear quests]\n2702 2708 2710 2712 11013\n[/clear quests]\n[giveup cost]\n1000 10000 100000 1000000\n[/giveup cost]\n[extract exp]\n2600463 0 1\n[/extract exp]\n[giveup delete item]\n2600463\n[/giveup delete item]";
        var withdrawal=LocalExpertJobCatalog.ParseJob(2,JobText+giveUp,Levels);
        Check.True(withdrawal.GiveUpCosts.SequenceEqual(new uint[]{1000,10000,100000,1000000}));
        Check.True(withdrawal.GiveUpClearQuests.SequenceEqual(new ushort[]{2702,2708,2710,2712,11013}));
        Check.Equal(2600463u,withdrawal.GiveUpDeleteItems.Single());
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(2,JobText+giveUp.Replace("11013","359"),Levels));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(2,JobText+giveUp.Replace("1000000","-1"),Levels));
        Check.Equal(201u,LocalExpertJobCatalog.ParseJob(2,JobText+"\n[only sell items]\n0 201\n[/only sell items]",Levels).OnlySellItems.Single());
        Check.Equal((ushort)193,job.SkillId);Check.Equal(133u,job.Levels[1].Experience);
        Check.Equal((byte)20,job.Levels[1].MinimumCharacterLevel);Check.Equal(101u,job.AutoRecipes[0].RecipeId);
        Check.Equal((byte)70,job.CompoundRates[3].SuccessPercent);Check.Equal((ushort)0,job.InitialDurability);
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(2,JobText.Replace("133 0","19 0"),Levels));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(2,JobText.Replace("193 1","191 1"),Levels));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(2,JobText,Levels.Replace("2 20","1 20")));
        var dis=LocalExpertJobCatalog.ParseJob(3,JobText.Replace("193 1","194 1")+"\n[endurance initial value]\n300\n[endurance repair cost]\n10000 300 15000 400\n[/endurance repair cost]\n[upgrade cost]\n1 0 2 30000\n[/upgrade cost]",Levels);
                const string repair="\n[endurance repair cost]\n10000 300 15000 400\n[/endurance repair cost]";
        Check.Equal(2,LocalExpertJobCatalog.ParseJob(2,JobText+repair+repair,Levels).Repairs.Length);
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(2,JobText+repair+repair.Replace("15000","16000"),Levels));
        Check.Equal((ushort)300,dis.InitialDurability);Check.Equal((ushort)400,dis.Repairs[1].MaximumDurability);Check.Equal(30000u,dis.Upgrades[1].Gold);
    }
    private static void Snapshot()
    {
        var texts=new Dictionary<string,string>{{"character/expertjob.etc",Levels},{"r101",RecipeText}};
        string noAuto=JobText.Replace("[auto learn recipe]\n1 101\n[/auto learn recipe]","");
        foreach(var (name,skill) in new[]{("enchanter",191),("alchemist",193),("disjointer",194),("doll_controller",192)})
            texts["character/expertjob/"+name+".exj"]=noAuto.Replace("193 1",skill+" 1");
        texts["character/expertjob/disjointer.exj"]+="\n"+LocalExpertJobDisassemblyResourceTests.Text;
        texts["character/expertjob/alchemist.exj"]=JobText+"\n[items]\n5 101 301 1 6 103 301 1\n[/items]";
        texts["r103"]=RecipeText+"\n[impossible contents]\n`enable`\n[/impossible contents]";
        texts["r102"]=RecipeText.Replace("193 1","191 1").Replace("[sub type]\n0","[sub type]\n1")
            .Replace("`[craftmanship]`","`[enchant]`").Replace("301 2","")+"\n[bead item]\n203 3\n[/bead item]";
        texts["character/expertjob/enchanter.exj"]+="\n[rarity recipe]\n[rarity]\n0\n[recipe]\n102\n[expert job level]\n1\n[base result]\n201 301 999 301\n[/base result]\n[/rarity]\n[/rarity recipe]";
        texts["card"]="[rarity]\n0\n[stackable type]\n`[material expert job]` 1\n[enchant table]\n[enchant index]\n0\n[/enchant index]\n[enchant index]\n1\n[/enchant index]\n[/enchant table]";
        var index=new Dictionary<long,string>{{101,"r101"},{102,"r102"},{103,"r103"},{201,"card"},{301,"bead"}};
        int reads=0;var catalog=new LocalExpertJobCatalog(p=>{reads++;return texts[p];},index);
        Check.True(catalog.FindJob(2) is null);Check.Equal(2,catalog.Prepare());Check.Equal(101u,catalog.FindRecipe(2,5)!.RecipeId);
        Check.True(catalog.TemplateIds.Contains(400u));
        Check.True(catalog.FindRecipe(103) is null);Check.True(catalog.DisabledRecipes.Contains(103u));
        Check.Equal(102u,catalog.FindJob(1)!.RarityRecipes.Single().RecipeId);
        Check.Equal((byte)0,catalog.FindJob(1)!.RarityRecipes.Single().Rarity);
        Check.True(catalog.FindRecipe(102)!.IsEnchant);Check.Equal(3u,catalog.FindRecipe(102)!.BeadMaterials[0].Count);
        Check.Equal(301u,catalog.FindCard(201)!.BeadId);Check.True(catalog.FindCard(999) is null);Check.True(catalog.UnavailableCards.Contains(999u));
        int before=reads;Check.Equal(2,catalog.Prepare());Check.Equal(before,reads);
        // Acquisition follows the existing intact recipe/card/consumable template owner.
        texts["r101"]+="\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]";
        texts["bead"]="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[waste]` 0\n[stack limit]\n100";
        Check.True(catalog.PrepareTemplates()>0);Check.True(catalog.PreparedTemplates.Any(t=>t.TemplateId==101));
        Check.True(catalog.UnsupportedTemplates.ContainsKey(202));
        before=reads;catalog.PrepareTemplates();Check.Equal(before,reads);
        texts["character/expertjob/alchemist.exj"]=JobText.Replace("1 101","1 999");
        var invalid=new LocalExpertJobCatalog(p=>texts[p],index);Check.Throws<InvalidDataException>(()=>invalid.Prepare());
        Check.True(invalid.FindJob(1) is null&&invalid.FindCard(201) is null);
    }
    private static void Recipe()
    {
        foreach(string family in new[]{"unlimited town and dungeon","teleport potion"})
        {
            string source="[minimum level]\n60\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`["+family+"]` 0\n[stack limit]\n1\n[expert type]\n`[alchemist]`";
            var acquired=LocalPvfGiftItemTemplates.Parse(500,false,source,new string('A',64),monsterTemplateSource:true);
            Check.Equal((ushort)65,acquired.FirstBagSlot);Check.Equal((ushort)120,acquired.LastBagSlot);
            Check.Equal(1u,acquired.StackLimit);Check.Equal(new string('A',64),acquired.ResourceHash);
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(500,false,source.Replace("]` 0","]` 1"),new string('A',64),monsterTemplateSource:true));
        }
        var r=LocalExpertJobCatalog.ParseRecipe(2,193,7,101,301,1,RecipeText);
        Check.Equal((byte)2,LocalExpertJobCatalog.ParseRecipe(2,193,7,101,301,1,RecipeText.Replace("[sub type]\n0","[sub type]\n2")).SubType);
        Check.Equal(2u,r.OutputCount);Check.Equal(7u,r.RecipeIndex);Check.Equal(202u,r.Materials[1].ItemId);
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseRecipe(2,193,7,101,302,1,RecipeText));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseRecipe(2,193,7,101,301,1,RecipeText+"\n[minimum level]\n80"));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseRecipe(2,193,7,101,301,1,RecipeText+"\n[unrecognized cost]\n500"));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseRecipe(2,193,7,101,301,1,RecipeText.Replace("[/input item]", "")));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseRecipe(2,193,7,101,301,1,RecipeText.Replace("201 3 202 4","201 3 201 4")));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseRecipe(2,193,7,101,301,1,RecipeText+"\n[need skill]\n193 1\n[/need skill]"));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseRecipe(2,193,7,101,301,1,RecipeText.Replace("193 1","193 2")));
    }
}
