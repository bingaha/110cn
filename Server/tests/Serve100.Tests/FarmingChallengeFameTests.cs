using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FarmingChallengeFameTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Legacy challenge compatibility counts the saved upgrade level once and never the red stat amount",LegacyValue);
        yield return ("Only indexed 110 farming challenges are prepared and ordinary entries remain required",IndexedChallenges);
    }
    private static Task IndexedChallenges()
    {
        var ordinary=LocalFarmingDungeonRules.OrdinaryIds;
        var challenges=LocalFarmingDungeonRules.ChallengeIds;
        var rows=ordinary.AddRange(challenges).ToDictionary(id=>(long)id,id=>$"dungeon/{id}.dgn");
        var index=new ResourceIndex("list/dungeon.lst",rows);
        uint[] Selected()=>LocalDungeonCatalog.FarmingEntries(index,LocalDungeonCatalog.RetiredDungeonIds(index))
            .Select(row=>row.Id).ToArray();
        Check.True(Selected().SequenceEqual(ordinary.AddRange(challenges)));
        rows.Remove(100000214);
        Check.True(Selected().SequenceEqual(ordinary.AddRange(challenges.Remove(100000214))));
        foreach(uint id in challenges)rows.Remove(id);
        Check.True(Selected().SequenceEqual(ordinary));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.FarmingEntries(index,ImmutableHashSet<uint>.Empty).ToArray());
        Check.True(LocalStormLaneRules.AllIds.All(LocalDungeonCatalog.RetiredDungeonIds(index).Contains));
        rows.Add(LocalStormLaneRules.NormalIds[0],"storm.dgn");
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.RetiredDungeonIds(index));
        foreach(uint id in LocalStormLaneRules.AllIds)rows[id]=$"storm/{id}.dgn";
        Check.True(LocalDungeonCatalog.RetiredDungeonIds(index).SetEquals(challenges));
        rows.Remove(100000002);
        Check.Throws<InvalidDataException>(()=>Selected());
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual level100 equipped red-stat instances survive cold MySQL reads and cannot independently admit challenge C16",ActualEquipment);
    }
    private static Task LegacyValue()
    {
        var template=new LocalItemTemplate(100,LocalItemKind.Equipment,9,64,21,1,50,100,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
        var item=new LocalItemAsset(Guid.NewGuid(),template,1,3,21,new(1,50,12,8,1,250),[],[]);
        var character=TownRouteCatalogTests.Character(100) with {Worn=[item]};
        long levelOnly=650+12*40+8*40;
        Check.Equal(levelOnly,LocalFarmingDungeonRules.Fame(character));
        foreach(ushort value in new ushort[]{1,12,250,ushort.MaxValue})
        {
            var changed=character with {Worn=[item with {Attributes=item.Attributes with {AmplificationValue=value}}]};
            Check.Equal(levelOnly,LocalFarmingDungeonRules.Fame(changed));
            Check.True(!LocalFarmingDungeonRules.ChallengeFameEligible(changed));
        }
        var ranked=character with {Stats=new(character.Stats.Values.SetItem("fame",9885))};
        Check.Equal(9885L,LocalFarmingDungeonRules.Fame(ranked));Check.True(LocalFarmingDungeonRules.ChallengeFameEligible(ranked));
        Check.True(!LocalFarmingDungeonRules.ChallengeFameEligible(ranked with {Stats=new(ranked.Stats.Values.SetItem("fame",0))}));
        return Task.CompletedTask;
    }
    private static async Task ActualEquipment()
    {
        string folder=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(folder,"Script.pvf"),Path.Combine(folder,"Client100Profile.json"));
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare([100322827,100140565,100345354]);
        foreach(var (path,value) in new[]{("equipment/character/common/ring/100322827.equ",616),
            ("equipment/character/common/pants/plate/100140565.equ",369),("equipment/character/common/support/100345354.equ",493)})
            Check.Equal(value,int.Parse(Regex.Match(resources.ReadText(path,1024*1024),@"(?m)^\[anti evil\]\s+(\d+)").Groups[1].Value));
        string antiEvil=resources.ReadText("etc/dungeonetc/antievilinfo.etc",1024*1024);
        foreach(uint id in LocalFarmingDungeonRules.ChallengeIds)
            Check.True(Regex.IsMatch(antiEvil,@"\[dungeon index\]\s+"+id+@"\s+\[difficult\]\s+`all`\s+9885\s+\[/difficult\]"));
        string fame=resources.ReadText("etc/famevalueinfo.etc",1024*1024);
        Check.True(fame.Contains("`separate upgrade`",StringComparison.Ordinal)&&fame.Contains("`normal upgrade`",StringComparison.Ordinal));
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await f.Save(f.Account.Selected! with {Level=100});
        var grants=new uint[]{100322827,100140565,100345354}.Select(id=>
        {
            var template=templates.Get(id)??throw new InvalidDataException("Actual equipped challenge source is unsupported: "+id);
            return LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow,12345);
        }).ToImmutableArray();
        var acquired=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],grants,new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,acquired,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // Model an existing upgraded save while its synthetic owner is offline.
        // New acquisition deliberately cannot mint pre-upgraded ordinary gear.
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await using(var db=await f.OpenMySqlAsync())
        {
            foreach(var row in LocalItemRules.All(f.Assets))
            {
                var changed=LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
                    {Reinforcement=12,AmplificationType=1,AmplificationValue=250,InitialAmplification=false});
                using var update=db.CreateCommand();
                update.CommandText="UPDATE local_item_assets SET attributes_json=@attributes,raw119=@raw WHERE instance_id=@id";
                update.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(changed.Attributes));
                update.Parameters.AddWithValue("@raw",changed.Raw119.ToArray());update.Parameters.AddWithValue("@id",row.InstanceId.ToString("N"));
                Check.Equal(1,await update.ExecuteNonQueryAsync());
            }
            using var revision=db.CreateCommand();revision.CommandText="UPDATE local_entry_characters SET revision=revision+1 WHERE id=@id";
            revision.Parameters.AddWithValue("@id",f.Account.Selected!.Id);Check.Equal(1,await revision.ExecuteNonQueryAsync());
        }
        var legacyRead=await f.ColdMySqlStoreAsync();
        using(var login=await legacyRead.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await legacyRead.PrepareSaveAsync(f.Account,f.Account with {Selected=f.Account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await ((ILocalAssetsStore)legacyRead).ReadAssetsAsync(f.Account,default);
        ushort sequence=1;
        foreach(uint id in new uint[]{100322827,100140565,100345354})
        {
            var row=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==id);
            var equipped=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,new(sequence++,0,row.Slot,id,1,3,row.Template.WornSlot,0,0,uint.MaxValue,0,0));
            using var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,equipped.Next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Check.True(!f.Account.Selected!.Stats.Values.ContainsKey("fame"));
        string before=JsonSerializer.Serialize(f.Assets.Worn.OrderBy(i=>i.Slot));
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);var cold=await f.ColdMySqlStoreAsync();
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await cold.PrepareSaveAsync(f.Account,f.Account with {Selected=f.Account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await ((ILocalAssetsStore)cold).ReadAssetsAsync(f.Account,default);
        Check.Equal(before,JsonSerializer.Serialize(f.Assets.Worn.OrderBy(i=>i.Slot)));
        Check.Equal(3,f.Account.Selected!.Worn.Length);Check.True(f.Account.Selected.Worn.All(i=>i.Attributes.AmplificationValue==250&&i.Attributes.Reinforcement==12));
        var executor=new LocalDungeonExecutor(cold,new Gate(),new Catalog(),new FoundationExecutor(),assetsStore:cold);
        var selector=await executor.ExecuteAsync(new LocalDungeonSelectCommand(0),Context(LocalDungeonState.Empty),default);
        Check.True(selector.Prepared is null);var opened=(LocalDungeonOutcome)selector.Outcome!;Check.Equal(LocalDungeonStatus.SelectorOpened,opened.Result);
        string facts=await f.ReadFactsAsync();
        foreach(uint id in LocalFarmingDungeonRules.ChallengeIds)
        {
            var challenge=new LocalDungeonExecutor(cold,new Gate(LocalFarmingDungeonRules.Gate(id)),new Catalog(),new FoundationExecutor(),assetsStore:cold);
            var selection=await challenge.ExecuteAsync(new LocalDungeonSelectCommand(0),Context(LocalDungeonState.Empty),default);
            Check.Equal(LocalDungeonStatus.SelectorOpened,((LocalDungeonOutcome)selection.Outcome!).Result);
            var effect=await challenge.ExecuteAsync(new LocalDungeonEnterCommand(id,true,0),Context(((LocalDungeonOutcome)selection.Outcome!).Run),default);
            Check.True(effect.Prepared is null);var outcome=(LocalDungeonOutcome)effect.Outcome!;
            Check.Equal(LocalDungeonStatus.Rejected,outcome.Result);Check.Equal(LocalDungeonRejection.ChallengeFameUnavailable,outcome.Rejection);
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        var ordinary=await executor.ExecuteAsync(new LocalDungeonEnterCommand(100000002,true,0),Context(opened.Run),default);
        using(var write=ordinary.Prepared){Check.True(write is not null);Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)write!.Success.Outcome!).Result);}
        await f.Save(f.Account.Selected with {Stats=new(f.Account.Selected.Stats.Values.SetItem("fame",9885))});
        var admitted=await executor.ExecuteAsync(new LocalDungeonEnterCommand(100000214,true,0),Context(opened.Run),default);
        using(var write=admitted.Prepared){Check.True(write is not null);Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)write!.Success.Outcome!).Result);}
        CommandContext Context(LocalDungeonState run)=>new(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalDungeonState),run)));
    }
    private sealed class Gate(int gate=183):ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>gate;
    }
    private sealed class Catalog:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>LocalFarmingDungeonRules.OrdinaryIds.AddRange(LocalFarmingDungeonRules.ChallengeIds)
            .Where(id=>LocalFarmingDungeonRules.Gate(id)==gate).ToImmutableArray();
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>LocalFarmingDungeonRules.Gate(id)==gate
            ?new(id,100,0,0,0,new(0,0,100,[])){EntryFatigueCost=0}:null;
    }
}
