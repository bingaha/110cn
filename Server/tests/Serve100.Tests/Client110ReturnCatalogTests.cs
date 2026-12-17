using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110ReturnCatalogTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN return catalog separates overlapping ids and multiple dungeon conditions", Catalog);
        yield return ("110CN return parses six milestones without exposing legacy account claims", SixMilestones);
        yield return ("110CN return rune completion requires three matching sockets and current owner", RuneProof);
        yield return ("110CN return mission activity counts only new validated dungeon receipts", Activity);
        yield return ("110CN return skill and equipment activity distinguish spending and discard", InventoryActivity);
    }

    private static Task Catalog()
    {
        string Mission(int id, string type, string conditions) => $"[mission]\n[id]\n{id}\n[level]\n100\n[type]\n`{type}`\n[condition]\n{conditions}\n[count]\n1\n[reward]\n9 3\n[/mission]\n";
        string source = "[benefit period]\n2419200\n[welcome reward]\n7 1 8 2\n" +
            "[return mission list]\n" + Mission(200, "dungeon clear", "11 12") + "[/return mission list]\n" +
            "[newbie mission list]\n" + Mission(200, "rune wear", "0") + "[/newbie mission list]\n" +
            "[return daily mission list]\n" + Mission(1, "proper dungeon clear - daily", "0") + "[/return daily mission list]\n" +
            "[newbie daily mission list]\n" + Mission(2, "proper dungeon clear - daily", "0") + "[/newbie daily mission list]\n" +
            "[return mission clear reward]\n10 9 1 20 9 2 30 9 3\n[/mission clear reward]\n" +
            "[newbie mission clear reward]\n10 9 1 20 9 2 30 9 3\n[/mission clear reward]\n";
        LocalItemTemplate Resolve(uint id) => new(id, LocalItemKind.Stackable, 65, 120, 0, 1000, 0, 1, ushort.MaxValue, new string('A', 64));
        var returning = Client110ReturnResourceCatalog.Parse(source, Resolve);
        var newbie = Client110ReturnResourceCatalog.Parse(source, Resolve, true);
        Check.Equal(2419200L, returning.BenefitSeconds);
        Check.Equal("dungeon clear", returning.Missions[200].Type);
        Check.True(returning.Missions[200].Conditions.SequenceEqual([11, 12]));
        Check.Equal("rune wear", newbie.Missions[200].Type);
        Check.Equal(3u, returning.Missions[200].Rewards.Single().Count);
        Check.True(returning.Missions[1].Daily && newbie.Missions[2].Daily);
        Check.True(Client110ReturnSupport.FromCatalog(returning).Catalog == returning);
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(
            source.Replace("[return daily mission list]", "[missing daily mission list]"), Resolve));
        Check.Equal(3u, returning.Accumulated[30].Single().Count);
        Check.Equal(returning.ResourceHash, newbie.ResourceHash);
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(source.Replace("11 12", "-1"), Resolve));
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(source.Replace("2419200", "0"), Resolve));
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(source.Replace("9 3", "9 0"), Resolve));
        var currency = Client110ReturnResourceCatalog.Parse(source.Replace("9 3", "490011648 500"), Resolve);
        Check.Equal(500u, currency.Missions[200].GuildCoins);
        Check.True(currency.Missions[200].Rewards.IsEmpty);
        return Task.CompletedTask;
    }

    private static Task SixMilestones()
    {
        string Mission(int id) => $"[mission]\n[id]\n{id}\n[level]\n1\n[type]\n`equipment disjoint`\n[count]\n1\n[reward]\n9 3\n[/mission]\n";
        string source = "[benefit period]\n2419200\n[welcome reward]\n7 1 8 2\n" +
            "[return mission clear reward]\n3 9 1 6 9 2 10 9 3 15 9 4 20 9 5 23 9 6\n[/return mission clear reward]\n" +
            "[return mission list]\n" + string.Concat(Enumerable.Range(301, 24).Where(id => id != 321).Select(Mission)) +
            "[/return mission list]\n";
        LocalItemTemplate Resolve(uint id) => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, new string('A', 64));
        var catalog = Client110ReturnResourceCatalog.Parse(source, Resolve);
        Check.Equal(Client110ReturnLayout.SixMilestonesWithoutDaily, catalog.Layout);
        Check.Equal(23, catalog.Missions.Count);
        Check.True(!catalog.Missions.ContainsKey(321) && catalog.Missions.Values.All(m => !m.Daily));
        Check.True(catalog.Accumulated.Keys.Order().SequenceEqual([3, 6, 10, 15, 20, 23]));
        Check.Equal(6u, catalog.Accumulated[23].Single().Count);
        Check.True(Client110ReturnSupport.FromCatalog(catalog) is { Catalog: null, DisabledReason: "SixMilestonesWithoutDaily" });
        var (account, before) = State();
        var character = account.Selected! with { Gameplay = account.Selected!.Gameplay with
            { Progression = LocalProgressionState.Empty with { Hp = 100 } } };
        account = account with { Selected = character, Characters = [character] };
        var state = new Client110ReturnState(10, 100) { Progress = catalog.Missions.Keys.ToImmutableDictionary(id => id, _ => 1) };
        Check.True(Client110ReturnRules.CanInteract(account, new(true, 0, null)));
        Check.Throws<InvalidDataException>(() => Client110ReturnRules.Plan(account, before, state,
            new(1, Client110ReturnOperation.ClaimAccumulated, 0), new(true, 0, null), catalog, 20, 1));
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(source, Resolve, newbie: true));
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(source.Replace("23 9 6", "20 9 6"), Resolve));
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(source.Replace("23 9 6", ""), Resolve));
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(source.Replace(Mission(324), ""), Resolve));
        Check.Throws<InvalidDataException>(() => Client110ReturnResourceCatalog.Parse(source + "[return daily mission list]\n", Resolve));
        return Task.CompletedTask;
    }

    private static (LocalAccountSnapshot, LocalAssetsSnapshot) State(ImmutableArray<LocalSpecialAsset> special = default)
    {
        var character = new LocalCharacter(101, 0, "Returner", 0, 110, 1, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 1, 0, 0, 0, 0, new string('A', 64))
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true,
                SpecialAssets = new(special.IsDefault ? [] : special) }
        };
        var account = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [character], character);
        return (account, new(account.OwnerGuid, account.Epoch, character.Id, 1, []));
    }

    private static Task RuneProof()
    {
        var talismanTemplate = new LocalSpecialTemplate(1, LocalSpecialItemKind.RuneTotem, 34, 0, 100, 1, new string('A', 64));
        var talisman = new LocalSpecialAsset(Guid.NewGuid(), talismanTemplate, 3, 34, new(1, 0), [])
        { Rune = new(Guid.NewGuid()) { First = 1, Second = 2, Third = 3 } };
        LocalSpecialAsset Stone(int index) => new(Guid.NewGuid(), new(checked((uint)(index + 2)), LocalSpecialItemKind.RuneStone,
            320, 0, 100, 1, new string('A', 64)) { RuneStone = new(0, 2, 3, (byte)(index + 1), 1) },
            46, (ushort)(320 + index), new(1, 0), []) { RuneStone = new(Guid.NewGuid()) };
        var rows = ImmutableArray.Create(talisman, Stone(0), Stone(1), Stone(2));
        var (account, assets) = State(rows);
        var mission = new Client110ReturnMission(218, "rune wear", 100, 1, [0], [], false);
        int Proof(LocalAccountSnapshot owner, LocalAssetsSnapshot items) => Client110ReturnMissionProof.Check(mission, owner, items, new(true, 0, null), 10, 20);
        Check.Equal(1, Proof(account, assets));
        Check.Equal(0, Proof(account, assets with { Epoch = 2 }));
        var missing = account.Selected! with { Gameplay = account.Selected!.Gameplay with { SpecialAssets = new(rows.RemoveAt(3)) } };
        Check.Equal(0, Proof(account with { Selected = missing }, assets));
        var wrongColor = rows[3] with { Template = rows[3].Template with { RuneStone = rows[3].Template.RuneStone! with { Camp = 4 } } };
        var invalid = account.Selected! with { Gameplay = account.Selected!.Gameplay with { SpecialAssets = new(rows.SetItem(3, wrongColor)) } };
        Check.Equal(0, Proof(account with { Selected = invalid }, assets));
        var expired = rows[3] with { Attributes = rows[3].Attributes with { ExpiresAt = 20 } };
        invalid = invalid with { Gameplay = invalid.Gameplay with { SpecialAssets = new(rows.SetItem(3, expired)) } };
        Check.Equal(0, Proof(account with { Selected = invalid }, assets));
        return Task.CompletedTask;
    }

    private static Task Activity()
    {
        var (account, before) = State();
        Guid run = Guid.NewGuid();
        var input = new LocalDungeonSettlementReceiptInput("v1", account.OwnerGuid, account.Epoch, 101, run,
            100002950, 0, 1, 1, new string('A', 64), 1000, [], "");
        var result = new LocalDungeonSettlementReceiptResult(1000, 0, []);
        string key = $"dungeon-settlement:v1:{account.OwnerGuid:N}:1:101:{run:N}:result";
        var receipt = new LocalRewardReceipt(key, JsonSerializer.Serialize(input), JsonSerializer.Serialize(result));
        var next = before with { Receipts = before.Receipts.Add(key, receipt) };
        var mission = new Client110ReturnMission(224, "dungeon clear", 110, 1, [100002950, 100002951], [], false);
        Check.Equal(1, Client110ReturnMissionProof.Observe(mission, account, before, account.Selected!, next));
        Check.Equal(0, Client110ReturnMissionProof.Observe(mission, account, next, account.Selected!, next));
        Check.Equal(0, Client110ReturnMissionProof.Observe(mission with { Conditions = [400001565] }, account, before, account.Selected!, next));
        Check.Equal(0, Client110ReturnMissionProof.Observe(mission, account, before, account.Selected!, next with { Epoch = 2 }));
        var daily = mission with { Id = 1, Type = "proper dungeon clear - daily", Count = 3, Daily = true };
        Check.Equal(1, Client110ReturnMissionProof.Observe(daily, account, before, account.Selected!, next));
        Check.Equal(0, Client110ReturnMissionProof.Observe(daily, account, next, account.Selected!, next));
        Check.Equal(0, Client110ReturnMissionProof.Observe(daily, account, before, account.Selected! with { Level = 109 }, next));
        return Task.CompletedTask;
    }

    private static Task InventoryActivity()
    {
        var (account, before) = State();
        var original = account.Selected! with { Gameplay = account.Selected!.Gameplay with
        { Progression = account.Selected.Gameplay.Progression with { Sp = 100 } } };
        account = account with { Selected = original, Characters = [original] };
        var trained = original with { Gameplay = original.Gameplay with
        { Skills = [new(1, 1, 0)], Progression = original.Gameplay.Progression with { Sp = 90 } } };
        var mission = new Client110ReturnMission(200, "skill setting", 1, 1, [0], [], false);
        Check.Equal(1, Client110ReturnMissionProof.Observe(mission, account, before, trained, before));
        Check.Equal(0, Client110ReturnMissionProof.Observe(mission, account, before,
            trained with { Gameplay = trained.Gameplay with { Progression = original.Gameplay.Progression } }, before));
        Check.Equal(0, Client110ReturnMissionProof.Observe(mission, account, before,
            trained with { Gameplay = trained.Gameplay with { SkillStyles = new(1, new([], 0, 0)) } }, before));
        var template = new LocalItemTemplate(1, LocalItemKind.Equipment, 9, 64, 14, 1, 10, 1, 1, new string('A', 64));
        var item = new LocalItemAsset(Guid.NewGuid(), template, 1, 0, 9, new(1, 10), new byte[119].ToImmutableArray(), []);
        var held = before with { Items = [item] };
        mission = mission with { Type = "equipment disjoint" };
        Check.Equal(1, Client110ReturnMissionProof.Observe(mission, account, held, original, before, LocalInventoryAction.Disassemble));
        Check.Equal(0, Client110ReturnMissionProof.Observe(mission, account, held, original, before, LocalInventoryAction.Discard));
        Check.Equal(0, Client110ReturnMissionProof.Observe(mission, account, held, original, held, LocalInventoryAction.Disassemble));
        mission = mission with { Type = "achieve antievil", Conditions = [5000] };
        var legacy = account with { Selected = original with { Stats = new(ImmutableDictionary<string, long>.Empty.Add("fame", 99999)) } };
        Check.Equal(0, Client110ReturnMissionProof.Check(mission, legacy, before, new(true, 0, null), 10, 20));
        Check.Equal(0, Client110ReturnMissionProof.Check(mission, legacy, before, new(true, 0, null), 10, 20, (_, _) => 4999));
        Check.Equal(1, Client110ReturnMissionProof.Check(mission, account, before, new(true, 0, null), 10, 20, (_, _) => 5000));
        return Task.CompletedTask;
    }
}
