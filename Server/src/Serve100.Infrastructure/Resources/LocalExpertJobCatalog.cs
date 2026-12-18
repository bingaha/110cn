using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

/// <summary>Startup-owned immutable definitions; gameplay lookups never access the archive.</summary>
public sealed partial class LocalExpertJobCatalog : ILocalExpertJobCatalog,ILocalExpertJobTutorialCatalog
{
    private readonly PvfResourceProvider? _provider;
    private readonly Func<string,string> _read;
    private readonly Func<IReadOnlyDictionary<long,string>> _index;
    private readonly Func<IReadOnlyDictionary<long,string>> _equipmentIndex;
    private readonly Func<string,string> _hash;
    private readonly Func<IReadOnlyDictionary<long,string>>? _questIndex;
    private ImmutableDictionary<ushort,LocalQuestDefinition> _tutorials=ImmutableDictionary<ushort,LocalQuestDefinition>.Empty;
    private readonly object _gate=new();
    public ImmutableArray<uint> DisabledRecipes {get;private set;}=[];
    public ImmutableDictionary<uint,string> UnsupportedRecipes {get;private set;}=ImmutableDictionary<uint,string>.Empty;
    public ImmutableArray<uint> UnavailableCards {get;private set;}=[];
    private sealed record Snapshot(ImmutableDictionary<byte,LocalExpertJobDefinition> Jobs,
        ImmutableDictionary<uint,LocalExpertJobRecipe> Recipes,ImmutableDictionary<(byte,uint),LocalExpertJobRecipe> RecipeIndices,
        ImmutableDictionary<uint,LocalExpertJobCard> Cards);
    private sealed record CachedExpertJobCatalog(LocalExpertJobDefinition[] Jobs,LocalExpertJobRecipe[] Recipes,
        LocalExpertJobCard[] Cards,LocalQuestDefinition[] Tutorials,uint[] DisabledRecipes,
        Dictionary<uint,string> UnsupportedRecipes,uint[] UnavailableCards);
    private Snapshot _snapshot=new(ImmutableDictionary<byte,LocalExpertJobDefinition>.Empty,
        ImmutableDictionary<uint,LocalExpertJobRecipe>.Empty,ImmutableDictionary<(byte,uint),LocalExpertJobRecipe>.Empty,
        ImmutableDictionary<uint,LocalExpertJobCard>.Empty);
    private static readonly string[] Names=["enchanter","alchemist","disjointer","doll_controller"];
    public LocalExpertJobCatalog(PvfResourceProvider resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        _provider=resources;
        _read=p=>resources.ReadText(p,resources.BudgetPolicy.MaxScriptBytes);
        _index=()=>resources.ReadCommerceIndex("stackable").Entries;
        _equipmentIndex=()=>resources.ReadCommerceIndex("equipment").Entries;
        _hash=p=>resources.Probe(p).Sha256;
        _questIndex=()=>resources.ReadIndex("quest",resources.BudgetPolicy.MaxListBytes).Entries;
    }
    internal LocalExpertJobCatalog(Func<string,string> read,IReadOnlyDictionary<long,string> index,
        IReadOnlyDictionary<long,string>? equipmentIndex=null)
    {
        _read=read;
        _index=()=>index;
        _equipmentIndex=()=>equipmentIndex??ImmutableDictionary<long,string>.Empty;
        _hash=p=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(read(p))));
    }
    public LocalExpertJobDefinition? FindJob(byte job)=>Volatile.Read(ref _snapshot).Jobs.GetValueOrDefault(job);
    public LocalExpertJobRecipe? FindRecipe(uint recipeId)=>Volatile.Read(ref _snapshot).Recipes.GetValueOrDefault(recipeId);
    public LocalExpertJobRecipe? FindRecipe(byte job,uint recipeIndex)=>Volatile.Read(ref _snapshot).RecipeIndices.GetValueOrDefault((job,recipeIndex));
    public LocalExpertJobCard? FindCard(uint cardId)=>Volatile.Read(ref _snapshot).Cards.GetValueOrDefault(cardId);
    public LocalQuestDefinition? FindTutorial(ushort id)=>Volatile.Read(ref _tutorials).GetValueOrDefault(id);
    public IEnumerable<uint> TemplateIds
    {
        get
        {
            var s=Volatile.Read(ref _snapshot);
            var dis=s.Jobs.GetValueOrDefault((byte)3)?.Disassembly;
            IEnumerable<uint> disassemblyIds=dis is null?[]:dis.Rows.Select(r=>r.ItemId).Concat(dis.Additional.Select(r=>r.ItemId)).Concat(dis.BigWin.Select(r=>r.ItemId)).Append(dis.SelfServiceItem);
            return s.Recipes.Values.SelectMany(r=>r.Materials.Concat(r.BeadMaterials).Select(m=>m.ItemId)
                .Append(r.RecipeId).Append(r.OutputItemId)).Concat(s.Cards.Values.SelectMany(c=>new[]{c.CardId,c.BeadId})).Concat(disassemblyIds).Concat(ExtractionTemplateIds).Where(id=>id!=0).Distinct();
        }
    }
    public int Prepare()
    {
        lock(_gate)
        {
            if(_snapshot.Jobs.Count!=0)return _snapshot.Recipes.Count;
            CachedExpertJobCatalog BuildCore()
            {
                var unavailableCards=ImmutableArray.CreateBuilder<uint>();
                var disabled=ImmutableArray.CreateBuilder<uint>();
                var unsupported=new Dictionary<uint,string>();
                var jobs=new Dictionary<byte,LocalExpertJobDefinition>();
                var recipes=new Dictionary<uint,LocalExpertJobRecipe>();
                var indices=new HashSet<(byte,uint)>();
                var cards=new Dictionary<uint,LocalExpertJobCard>();
                var additionalCardRecipes=new Dictionary<(uint Card,uint Bead),List<uint>>();
                var index=_index();string common=_read("character/expertjob.etc");
                string Item(uint id)=>index.TryGetValue(id,out string? path)?_read(path):throw Invalid("missing item "+id);
                for(byte job=1;job<=4;job++)
                {
                    string text=_read("character/expertjob/"+Names[job-1]+".exj");var definition=ParseJob(job,text,common);jobs.Add(job,definition);
                    var values=Numbers(Section(text,"items"),4);
                    for(int i=0;i<values.Length;i+=4)
                    {
                        Require(recipes.Count+disabled.Count+unsupported.Count<4096,"recipe capacity");byte level=Level(values[i+3]);
                        string recipeText=Item(U(values[i+1]));
                        var recipeFields=Fields(recipeText);
                        if(Section(recipeText,recipeFields,"impossible contents")=="`enable`"){disabled.Add(U(values[i+1]));continue;}
                        LocalExpertJobRecipe recipe;
                        try{recipe=ParseRecipe(job,definition.SkillId,U(values[i]),U(values[i+1]),U(values[i+2]),level,recipeText,recipeFields);}
                        catch(InvalidDataException error){unsupported.Add(U(values[i+1]),error.Message);continue;}
                        Require(recipes.TryAdd(recipe.RecipeId,recipe)&&indices.Add((job,recipe.RecipeIndex)),"duplicate recipe");
                    }
                    if(job==1)
                    foreach(string rarityBlock in Blocks(text,"rarity"))
                    {
                        var rarityFields=Fields(rarityBlock);
                        byte rarity=checked((byte)Scalar(rarityBlock,rarityFields,"rarity"));uint recipeId=Scalar(rarityBlock,rarityFields,"recipe");byte level=Level(Scalar(rarityBlock,rarityFields,"expert job level"));
                        var recipe=ParseRecipe(job,definition.SkillId,uint.MaxValue,recipeId,0,level,Item(recipeId));
                        Require(recipe.IsEnchant&&recipes.TryAdd(recipeId,recipe),"rarity recipe");
                        var pairs=Numbers(Section(rarityBlock,rarityFields,"base result"),2);
                        for(int i=0;i<pairs.Length;i+=2)
                        {
                            Require(cards.Count+unavailableCards.Count<4096,"card capacity");uint cardId=U(pairs[i]),beadId=U(pairs[i+1]);
                            if(!index.ContainsKey(cardId)||!index.ContainsKey(beadId)){unavailableCards.Add(cardId);continue;}
                            string cardText=Item(cardId);
                            var cardFields=Fields(cardText);
                            if(Scalar(cardText,cardFields,"rarity")!=rarity)
                            {
                                if(!additionalCardRecipes.TryGetValue((cardId,beadId),out var registrations))
                                    additionalCardRecipes.Add((cardId,beadId),registrations=[]);
                                registrations.Add(recipeId);
                                continue;
                            }
                            Require(Section(cardText,cardFields,"stackable type")=="`[material expert job]` 1","card family");
                            var enchantIndices=Blocks(Block(cardText,"enchant table"),"enchant index").Select(b=>Scalar(b,"enchant index")).ToImmutableArray();
                            Require(!enchantIndices.IsEmpty&&enchantIndices.Distinct().Count()==enchantIndices.Length,"card enchant indices");
                            // Some cards are listed in both unique and legendary categories. The card's own rarity is authoritative.
                            Require(cards.TryAdd(cardId,new(cardId,rarity,level,beadId,recipeId,enchantIndices)),"duplicate card");
                        }
                    }
                }
                // Keep the card's actual rarity and profession level. Extra recipes are valid
                // only where the PVF independently registers the exact same card and bead pair.
                foreach(var (cardId,card) in cards.ToArray())
                    if(additionalCardRecipes.TryGetValue((cardId,card.BeadId),out var registrations))
                        cards[cardId]=card with {AdditionalRecipeIds=registrations.Distinct().ToImmutableArray()};
                foreach(var j in jobs.Values)foreach(var auto in j.AutoRecipes)
                    Require(recipes.TryGetValue(auto.RecipeId,out var r)&&r.Job==j.Job&&r.RequiredLevel<=auto.Level,"automatic recipe reference");
                var tutorials=new List<LocalQuestDefinition>();
                if(_questIndex is not null)
                {
                    var quests=_questIndex();
                    foreach(ushort id in new ushort[]{11009,11015,10021,11018})
                        if(quests.TryGetValue(id,out string? path))
                        {
                            try{var q=LocalQuestCatalog.Parse(id,_read(path));if(q.Kind==LocalQuestKind.ExpertTutorial) tutorials.Add(q);}
                            catch(InvalidDataException){ /* Unconfirmed replacement tutorials cannot gain operation progress. */ }
                        }
                }
                return new(jobs.Values.ToArray(),recipes.Values.ToArray(),cards.Values.ToArray(),tutorials.ToArray(),
                    disabled.ToArray(),unsupported,unavailableCards.Distinct().ToArray());
            }
            var prepared=_provider is not null
                ?_provider.Cached("expert-job-catalog-v1","all",BuildCore)
                :BuildCore();
            var jobsMap=prepared.Jobs.ToImmutableDictionary(j=>j.Job);
            var recipesMap=prepared.Recipes.ToImmutableDictionary(r=>r.RecipeId);
            var indicesMap=prepared.Recipes.Where(r=>r.RecipeIndex!=uint.MaxValue).ToImmutableDictionary(r=>(r.Job,r.RecipeIndex));
            var cardsMap=prepared.Cards.ToImmutableDictionary(c=>c.CardId);
            Volatile.Write(ref _tutorials,prepared.Tutorials.ToImmutableDictionary(t=>t.Id));
            DisabledRecipes=[..prepared.DisabledRecipes];
            UnsupportedRecipes=prepared.UnsupportedRecipes.ToImmutableDictionary();
            UnavailableCards=[..prepared.UnavailableCards];
            Volatile.Write(ref _snapshot,new(jobsMap,recipesMap,indicesMap,cardsMap));
            return recipesMap.Count;
        }
    }
    public static LocalExpertJobDefinition ParseJob(byte job,string text,string common)
    {
        Require(job is >=1 and <=4,"job identity");
        var fields=Fields(text);var commonFields=Fields(common);
        var skill=Numbers(Section(text,fields,"skill"),2);
        ushort expected=LocalExpertJobSkills.SkillId(job);Require(skill.Length==2&&skill[0]==expected&&skill[1]==1,"job skill");
        var limits=Numbers(Section(common,commonFields,"expertjob level limit"),2);Require(limits.Length is >0 and <=510,"level limits");
        var expText=Section(text,fields,"expertness exp");var expMatches=Regex.Matches(expText,@"(\d+)\s+(\d+)\s+`[^`]*`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        Require(expMatches.Count*2==limits.Length&&Regex.Replace(expText,@"\d+\s+\d+\s+`[^`]*`","",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Trim().Length==0,"experience table");
        var levels=ImmutableArray.CreateBuilder<LocalExpertJobLevel>();uint previous=0;
        for(int i=0;i<expMatches.Count;i++)
        {uint exp=uint.Parse(expMatches[i].Groups[1].Value,CultureInfo.InvariantCulture);Require(exp>previous&&expMatches[i].Groups[2].Value=="0"&&limits[i*2]==i+1,"experience progression");previous=exp;levels.Add(new((byte)(i+1),exp,Level(limits[i*2+1])));}
        var auto=Numbers(Section(text,fields,"auto learn recipe"),2);var autoRecipes=ImmutableArray.CreateBuilder<LocalExpertJobAutoRecipe>();
        for(int i=0;i<auto.Length;i+=2){Require(auto[i]<=levels.Count&&auto[i+1]>0,"automatic recipe");autoRecipes.Add(new(Level(auto[i]),U(auto[i+1])));}
        Require(autoRecipes.Select(r=>r.RecipeId).Distinct().Count()==autoRecipes.Count,"duplicate automatic recipe");
        var compound=Numbers(Section(text,fields,"compound rate"),4);var rates=ImmutableArray.CreateBuilder<LocalExpertJobCompoundRate>();
        for(int i=0;i<compound.Length;i+=4){Require(compound[i] is >=-2 and <=2&&compound[i+1] is >=0 and <=100&&compound[i+2]>=0&&compound[i+3]>=compound[i+2],"compound rate");rates.Add(new((int)compound[i],(byte)compound[i+1],U(compound[i+2]),U(compound[i+3])));}
        Require(rates.Select(r=>r.LevelDifference).Distinct().Count()==rates.Count,"duplicate compound rate");
        uint initial=Scalar(text,fields,"endurance initial value",false);Require(initial<=ushort.MaxValue,"initial endurance");
        var repair=Numbers(Section(text,fields,"endurance repair cost"),2);var repairs=ImmutableArray.CreateBuilder<LocalExpertJobRepair>();
        Require(repair.Length==0||repair.Length==levels.Count*2,"repair level count");
        for(int i=0;i<repair.Length;i+=2){Require(repair[i]>0&&repair[i+1] is >0 and <=ushort.MaxValue,"repair cost");repairs.Add(new((byte)(i/2+1),U(repair[i]),(ushort)repair[i+1]));}
        var upgrade=Numbers(Section(text,fields,"upgrade cost"),2);var upgrades=ImmutableArray.CreateBuilder<LocalExpertJobUpgrade>();
        for(int i=0;i<upgrade.Length;i+=2){Require(upgrade[i]==i/2+1&&upgrade[i]<=levels.Count&&upgrade[i+1]>=0,"upgrade cost");upgrades.Add(new(Level(upgrade[i]),U(upgrade[i+1])));}
        var storeCharge=Numbers(Section(text,fields,"limit store charge"),1);
        Require(storeCharge.Length==0||job is 1 or 3&&storeCharge.Length==1
            &&storeCharge[0] is >=0 and <=int.MaxValue,"maximum shop fee");
        var enchantLoss=job==1?Numbers(Section(text,fields,"endurance reduce"),2):[];
        Require(enchantLoss.Length==0||enchantLoss.Length==2&&enchantLoss[0]>=0&&enchantLoss[0]<=ushort.MaxValue&&enchantLoss[1] is >=1 and <=11,"enchant endurance");
        var cardExperience=ParseMonsterCardExperience(job,Section(text,fields,"monstercard exp"),levels.Count);
        var product=Numbers(Section(text,fields,"product exp"),3);var products=ImmutableArray.CreateBuilder<LocalExpertJobProductExperience>();
        for(int i=0;i<product.Length;i+=3){Require(product[i]>0&&product[i+1]>=0&&product[i+2]>=product[i+1],"product experience");products.Add(new(U(product[i]),U(product[i+1]),U(product[i+2])));}
        var sell=Numbers(Section(text,fields,"only sell items"),2);var onlySell=ImmutableArray.CreateBuilder<uint>();var sellIndices=new HashSet<uint>();
        for(int i=0;i<sell.Length;i+=2){Require(sellIndices.Add(U(sell[i]))&&sell[i+1]>0,"only-sell index");onlySell.Add(U(sell[i+1]));}
        Require(onlySell.Distinct().Count()==onlySell.Count,"duplicate only-sell item");
        var rarityRecipes=Blocks(text,"rarity").Select(block=>{var bf=Fields(block);return new LocalExpertJobRarityRecipe(checked((byte)Scalar(block,bf,"rarity")),Scalar(block,bf,"recipe"),Level(Scalar(block,bf,"expert job level")));}).ToImmutableArray();
        Require((job==1||rarityRecipes.IsEmpty)&&rarityRecipes.All(r=>r.RecipeId>0&&r.RequiredLevel<=levels.Count)
            &&rarityRecipes.Select(r=>r.Rarity).Distinct().Count()==rarityRecipes.Length,"rarity recipe map");
        var giveUpCosts=Numbers(Section(text,fields,"giveup cost"),1);
        var giveUpQuests=Numbers(Section(text,fields,"clear quests"),1);
        var giveUpItems=Numbers(Section(text,fields,"giveup delete item"),1);
        if(giveUpCosts.Length!=0||giveUpQuests.Length!=0||giveUpItems.Length!=0)
        {
            Require(giveUpCosts.Length is >0 and <=9&&giveUpCosts.All(value=>value is >0 and <=int.MaxValue),"give-up cost");
            Require(giveUpQuests.All(id=>id is >0 and <=ushort.MaxValue&&LocalExpertJobRules.IsProfessionQuest((ushort)id))
                &&giveUpQuests.Distinct().Count()==giveUpQuests.Length
                &&giveUpQuests.Count(id=>LocalExpertJobRules.EnrollmentJob((ushort)id)!=0)==4,"give-up quest identity");
            var extractionTools=Numbers(Section(text,fields,"extract exp"),3).Where((_,i)=>i%3==0).ToHashSet();
            Require(giveUpItems.All(id=>id is >0 and <=int.MaxValue&&extractionTools.Contains(id))
                &&giveUpItems.Distinct().Count()==giveUpItems.Length,"give-up extractor identity");
        }
        return new(job,expected,levels.ToImmutable(),autoRecipes.ToImmutable(),rates.ToImmutable(),(ushort)initial,repairs.ToImmutable(),upgrades.ToImmutable(),products.ToImmutable())
        {
            MaximumShopFee=storeCharge.Length==0?null:U(storeCharge[0]),
            GiveUpCosts=giveUpCosts.Select(U).ToImmutableArray(),
            GiveUpClearQuests=giveUpQuests.Select(id=>checked((ushort)id)).ToImmutableArray(),
            GiveUpDeleteItems=giveUpItems.Select(U).ToImmutableArray(),
            EnchantDurabilityReduction=enchantLoss.Length==0?(ushort)0:checked((ushort)enchantLoss[0]),EnchantDurabilityMinimumLevel=enchantLoss.Length==0?(byte)0:checked((byte)enchantLoss[1]),MonsterCardExperience=cardExperience,Disassembly=job==3&&Section(text,fields,"disjoint result").Length!=0?ParseDisassembly(text,common):null,RarityRecipes=rarityRecipes,OnlySellItems=onlySell.ToImmutable()};
    }
    public static LocalExpertJobRecipe ParseRecipe(byte job,ushort skillId,uint recipeIndex,uint recipeId,uint outputId,byte level,string text)
        =>ParseRecipe(job,skillId,recipeIndex,recipeId,outputId,level,text,Fields(text));
    private static LocalExpertJobRecipe ParseRecipe(byte job,ushort skillId,uint recipeIndex,uint recipeId,uint outputId,byte level,string text,Field[] fields)
    {
        Require(job is >=1 and <=4&&recipeId>0&&level>0,"recipe identity");
        string[] allowed=["name","explain","flavor text","grade","rarity","usable job","attach type","price","value","icon","field image",
            "stackable type","move wav","string data","sub type","int data","input item","output item","need skill","bead item",
            "item category","expertjob only","impossible contents","minimum level","weight","stack limit"];
        Require(fields.All(f=>allowed.Contains(f.Name.TrimStart('/'),StringComparer.Ordinal)),"unrecognized recipe field");
        foreach(string block in new[]{"usable job","string data","int data","input item","output item","need skill","bead item","item category","expertjob only","impossible contents"})
        {
            var opens=fields.Where(f=>f.Name==block).ToArray();var closes=fields.Where(f=>f.Name=="/"+block).ToArray();
            Require(opens.Length==closes.Length&&opens.Length<=1&&(opens.Length==0||opens[0].End==closes[0].Start),"malformed recipe block "+block);
        }
        Require(Section(text,fields,"minimum level") is "" or "0" or "1"&&Section(text,fields,"usable job") is "" or "`[all]`","recipe character qualification");
        Require(Section(text,fields,"impossible contents").Length==0,"disabled recipe");
        Require(Section(text,fields,"stackable type")=="`[recipe]` 0"&&Section(text,fields,"int data")=="2","recipe family "+recipeId);
        uint subType=Scalar(text,fields,"sub type");
        bool enchant=subType==1;
        Require(Section(text,fields,"string data")==(enchant?"`[enchant]`":"`[craftmanship]`")&&(subType<=1||job==2&&subType==2),"recipe action "+recipeId);
        var skill=Numbers(Section(text,fields,"need skill"),2);Require(skill.Length==2&&skill[0]==skillId&&skill[1]>0&&skill[1]<=level,"recipe skill "+recipeId);
        var materials=Materials(Section(text,fields,"input item"));Require(!materials.IsEmpty,"recipe input");
        var output=Numbers(Section(text,fields,"output item"),2);
        Require(enchant?job==1&&outputId==0&&output.Length==0:output.Length==2&&output[0]==outputId&&outputId>0&&output[1]>0,"recipe output "+recipeId+" expected "+outputId+" actual "+string.Join(",",output));
        string expert=Section(text,fields,"expertjob only");if(expert.Length!=0)Require(expert==$"`{Names[job-1]}` {level}","recipe expert requirement");
        return new(recipeId,job,level,recipeIndex,outputId,enchant?0:U(output[1]),materials){IsEnchant=enchant,SubType=checked((byte)subType),BeadMaterials=Materials(Section(text,fields,"bead item"))};
    }
    private static ImmutableArray<LocalExpertJobMaterial> Materials(string text)
    {
        var values=Numbers(text,2);var result=ImmutableArray.CreateBuilder<LocalExpertJobMaterial>();
        for(int i=0;i<values.Length;i+=2){Require(values[i]>0&&values[i+1]>0,"material identity/count");result.Add(new(U(values[i]),U(values[i+1])));}
        Require(result.Select(m=>m.ItemId).Distinct().Count()==result.Count,"duplicate material");return result.ToImmutable();
    }
    private static long[] Numbers(string text,int width)
    {
        var tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);Require(tokens.Length%width==0,"incomplete numeric row");
        return tokens.Select(t=>long.TryParse(t,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var n)?n:throw Invalid("non-integer field")).ToArray();
    }
    private static ImmutableArray<LocalExpertJobMonsterCardExperience> ParseMonsterCardExperience(byte job,string text,int levelCount)
    {
        var result=ImmutableArray.CreateBuilder<LocalExpertJobMonsterCardExperience>();
        var tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length==0)return [];
        var values=tokens.Select(t=>long.TryParse(t,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var n)?n:throw Invalid("non-integer field")).ToArray();
        foreach(int width in new[]{11,10})
        {
            if(values.Length%width!=0)continue;
            result.Clear();
            bool valid=true;int rows=values.Length/width;
            for(int row=0;row<rows&&valid;row++)
            {
                int i=row*width;
                int offset=width-10;
                // 34.3.5.6 inserts an additional reserved column before the experience range.
                // All current rows are zero; reject non-zero values until their semantics are confirmed.
                bool newColumnsZero=values[i+7]==0&&(width!=11||values[i+8]==0);
                valid=job==1&&values[i]==row+1&&values[i]<=levelCount&&newColumnsZero
                    &&values.Skip(i+1).Take(6).All(value=>value>=0&&value<=100)
                    &&values[i+8+offset]>=0&&values[i+9+offset]>=values[i+8+offset];
                if(!valid)break;
                result.Add(new(checked((byte)values[i]),values.Skip(i+1).Take(5).Select(value=>checked((byte)value)).ToImmutableArray(),
                    checked((byte)values[i+6]),U(values[i+8+offset]),U(values[i+9+offset])));
            }
            if(valid)return result.ToImmutable();
        }
        throw Invalid("monster-card experience");
    }
    private static uint U(long n){Require(n is >=0 and <=uint.MaxValue,"unsigned value");return (uint)n;}
    private static byte Level(long n){Require(n is >0 and <=byte.MaxValue,"level");return (byte)n;}
    private static uint Scalar(string text,string tag,bool required=true)
        =>Scalar(text,Fields(text),tag,required);
    private static uint Scalar(string text,Field[] fields,string tag,bool required=true)
    {string s=Section(text,fields,tag);if(!required&&s.Length==0)return 0;var n=Numbers(s,1);Require(n.Length==1,"scalar "+tag);return U(n[0]);}
    private sealed record Field(string Name,int Start,int Body,int End);
    private static Field[] Fields(string text)
    {
        var markers=new List<(string Name,int Start,int Body)>();
        for(int at=0;at<text.Length;at++)
        {
            char ch=text[at];
            if(ch=='`')
            {
                int closeQuote=text.IndexOf('`',at+1);
                if(closeQuote>=0)at=closeQuote;
                continue;
            }
            if(ch!='['||(at>0&&text[at-1]!='\n'))continue;
            int lineEnd=text.IndexOf('\n',at);
            if(lineEnd<0)lineEnd=text.Length;
            int close=text.IndexOf(']',at+1);
            if(close<=at+1||close>=lineEnd)continue;
            bool valid=true;
            for(int k=at+1;k<close;k++){if(text[k]=='\r'){valid=false;break;}}
            if(!valid)continue;
            int tailEnd=lineEnd;
            if(tailEnd>close+1&&text[tailEnd-1]=='\r')tailEnd--;
            for(int k=close+1;k<tailEnd;k++){if(text[k] is not (' ' or '\t')){valid=false;break;}}
            if(!valid)continue;
            markers.Add((text[(at+1)..close],at,lineEnd));
            at=lineEnd;
        }
        var result=new Field[markers.Count];
        for(int i=0;i<markers.Count;i++)
        {
            var m=markers[i];
            int end=i+1<markers.Count?markers[i+1].Start:text.Length;
            result[i]=new(m.Name,m.Start,m.Body,end);
        }
        return result;
    }
    private static string Section(string text,string tag)=>Section(text,Fields(text),tag);
    private static string Section(string text,Field[] fields,string tag)
    {
        string? first=null;int count=0;
        for(int i=0;i<fields.Length;i++)
        {
            if(fields[i].Name!=tag)continue;
            string value=text[fields[i].Body..fields[i].End].Trim();
            if(count==0)first=value;
            else Require(tag=="endurance repair cost"&&value==first,"duplicate field "+tag);
            count++;
        }
        return first??"";
    }
    private static IEnumerable<string> Blocks(string text,string tag)
    {
        var fields=Fields(text);for(int i=0;i<fields.Length;i++)if(fields[i].Name==tag)
        {int end=Array.FindIndex(fields,i+1,f=>f.Name=="/"+tag);Require(end>=0,"unclosed block "+tag);yield return text[fields[i].Start..fields[end].Start];i=end;}
    }
    private static string Block(string text,string tag)
    {var blocks=Blocks(text,tag).ToArray();Require(blocks.Length==1,"missing or duplicate block "+tag);return blocks[0];}
    private static InvalidDataException Invalid(string reason)=>new("Invalid expert-job resource: "+reason);
    private static void Require(bool ok,string reason){if(!ok)throw Invalid(reason);}
}
