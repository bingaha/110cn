using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110AdvancedDungeonResourceFlowTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        string? pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (!string.IsNullOrWhiteSpace(pvf) && !string.IsNullOrWhiteSpace(profile))
        {
            yield return ("110CN actual PVF advanced clear pools and direct box delivery",
                () => VerifyClearPools(pvf, profile));
            yield return ("110CN actual PVF advanced dungeon routes and authoritative terminal room criteria",
                () => VerifyRoutes(pvf, profile));
        }
    }

    private static Task VerifyClearPools(string pvf, string profile)
    {
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var templates = new LocalPvfItemTemplates(provider);
        var rewards = new Client110AdvancedRewardCatalog(provider, templates);
        uint[] dungeons = [100002627, 400001392, 100003315, 100003312, 100003318];
        foreach (uint dungeon in dungeons)
        for (int tier = 0; tier < 3; tier++)
        foreach (bool last in new[] { false, true })
        {
            var items = rewards.Draw(dungeon, tier, 0, 1, n => last ? n - 1 : 0);
            Check.True(items.Length > 0 && items.All(item =>
                item.Count > 0 && item.Id != 490000001 && templates.Get(item.Id) != null));
            if (dungeon is 100003312 or 100003318)
            {
                Check.True(items.Any(item => item.Id == 10343400) && items.All(item => item.Id != 10345834));
                Check.True(items[^1].Id != 10343400 && items[^1].Count == 1);
            }
            else
                Check.True(items.Any(item => item.Id == 10333178));
        }
        return Task.CompletedTask;
    }

    private static Task VerifyRoutes(string pvf, string profile)
    {
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare();
        var catalog = new LocalDungeonCatalog(provider, quests);
        var character = new LocalCharacter(1001, 0, "AdvancedResourceFlow", 0, 110, 1700000000, 1,
            new(ImmutableDictionary<string, long>.Empty), 140, 2, 565, 234, 0, 0, new string('B', 64))
        {
            Gameplay = new([], new(0, 50, 0, 1, 156, 156, 20261124, 10000, 8000),
                LocalQuestState.Empty, Initialized: true)
        };

        var quest = quests.Get(21117) ?? throw new InvalidOperationException("Native Arbitrator story quest 21117 is absent");
        var story = character with
        {
            Gameplay = character.Gameplay with
            {
                Quests = LocalQuestState.Empty with { Cleared = quest.Required.First().ToImmutableDictionary(q => q, _ => (byte)1) }
            }
        };
        story = LocalQuestsRules.Accept(story, new LocalAssetsSnapshot(Guid.NewGuid(), 1, story.Id, story.Revision, []), quest, quests);

        uint[] storm = [100003221, 100003220, 100003294, 100003295, 100003296, 100003297, 400002192, 400002193];
        (int Gate, uint[] Dungeons)[] combatRoutes =
        [
            (323, [400001561, 400001392]),
            (325, LocalDungeonCatalog.NoblesseCodeBoardDungeonIds),
            (328, [100002627]),
            (340, storm),
            (346, [100003315]),
            (350, [100003305, 100003395, .. storm]),
            (355, [100003322, 100003323, 100003324, 100003325]),
            (356, [100003312]),
            (357, [100003318])
        ];

        foreach (var (gate, dungeons) in combatRoutes)
        foreach (uint dungeon in dungeons)
        {
            byte[] difficulties = dungeon switch
            {
                100003220 or 100003296 or 400002193 => [1],
                100003294 or 100003297 => [2],
                100003325 => [0, 3],
                _ => [0]
            };
            uint[] seeds = dungeon == 100003305 ? [0, 1, 2, 3] : [0];
            foreach (byte difficulty in difficulties)
            foreach (uint seed in seeds)
            {
                var selected = dungeon == 100003395 ? story : character;
                var definition = catalog.GetForCharacter(gate, dungeon, selected, 0,
                    dungeon == 100003395 ? [(ushort)21117] : [], difficulty, seed)
                    ?? throw new InvalidOperationException($"Gate {gate}, dungeon {dungeon}, difficulty {difficulty}, seed {seed} is absent");
                Check.Equal(dungeon, definition.Id);
                if (dungeon == 100003305)
                    Check.Equal((byte)seed, definition.MazeIndex);
                if (dungeon == 100003325)
                    Check.Equal((byte)(difficulty < 3 ? 0 : 1), definition.MazeIndex);
                VerifyRoute(gate, selected.Id, definition);
            }
        }

        return Task.CompletedTask;
    }

    private static void VerifyRoute(int gate, ushort characterId, LocalDungeonDefinition definition)
    {
        string name = $"Gate {gate}, dungeon {definition.Id}, maze {definition.MazeIndex}";
        var start = new LocalDungeonState(Guid.NewGuid(), 1, characterId, LocalDungeonPhase.Ready, gate, [definition.Id])
        {
            Definition = definition,
            Room = definition.Start,
            ActorFirst = 402
        };
        var rooms = LocalDungeonNavigation.OrderedRooms(definition);
        var boss = rooms.Single(room => room.X == definition.BossX && room.Y == definition.BossY);
        if (definition.Id == 400001561)
        {
            Check.True(start.Room is { MapId: 400004250 } opening && opening.Monsters.Length == 2
                && opening.Monsters.All(monster => monster is { Code: 407003394, Type: 0, BlocksRoom: false })
                && opening.PassiveObjectCodes.Contains(490018935u),
                $"{name} must preserve both AT-5T walkers without requiring a death");
            Check.Equal(boss.MapId, LocalDungeonNavigation.Destination(start, boss.X, boss.Y).MapId);
        }

        var visited = new HashSet<(byte X, byte Y)> { (definition.Start.X, definition.Start.Y) };
        var pending = new Queue<LocalDungeonRoom>();
        pending.Enqueue(definition.Start);
        bool reachedTerminal = false;

        while (pending.TryDequeue(out var room))
        {
            var current = start with { Room = room };
            ushort first = LocalDungeonNavigation.ActorBase(current);
            var blockers = room.Monsters.Select((monster, index) => (monster, index)).Where(row => row.monster.BlocksRoom).ToArray();
            var after = current with
            {
                DeadActors = blockers.Where(row => RequiredDeath(definition.Id, room.MapId, row.monster.Code))
                    .Select(row => checked((ushort)(first + row.index))).ToImmutableHashSet()
            };
            bool roomCleared = LocalDungeonCombatRules.RoomCleared(after, room)
                || LocalDungeonCombatRules.Client110CoreBossCleared(after, room);
            Check.True(roomCleared, $"{name} room {room.MapId} is blocked after required deaths");
            bool terminal = LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(current, after, room, roomCleared, cinematic: false);
            Check.True((room == boss) == terminal, $"{name} has an unexpected terminal result in map {room.MapId}");

            if (terminal)
            {
                reachedTerminal = true;
                if (definition.Id == LocalDungeonCombatRules.ArbitratorDungeonId)
                {
                    var pillar = blockers.Single(row => LocalDungeonCombatRules.IsArbitratorDropDummy(definition, row.monster));
                    var beforePillar = after with { DeadActors = after.DeadActors.Remove(checked((ushort)(first + pillar.index))) };
                    Check.True(!LocalDungeonCombatRules.RoomCleared(beforePillar, room)
                        && !LocalDungeonCombatRules.DungeonClearEvidence(beforePillar, room, cinematic: false),
                        $"{name} must wait for the phase-2 drop pillar");
                }
                continue;
            }

            after = after with { ClearedRooms = after.ClearedRooms.Add((room.X, room.Y)) };
            foreach (var target in rooms)
            {
                if (visited.Contains((target.X, target.Y)))
                    continue;
                try
                {
                    LocalDungeonNavigation.Destination(after, target.X, target.Y);
                }
                catch (InvalidDataException)
                {
                    continue;
                }
                visited.Add((target.X, target.Y));
                pending.Enqueue(target);
            }
        }

        Check.True(reachedTerminal, $"{name} cannot reach terminal map {boss.MapId} using native room moves");
    }

    private static bool RequiredDeath(uint dungeon, uint map, uint monster) => (dungeon, map) switch
    {
        (400001974, 400005315) => monster == 407003975,
        (100003315, 100008790) => monster == 109015863,
        (400001978, 400005386) => monster == 407003785,
        (100003315, 100008800) => monster == 109015855,
        (400002003 or 400002004 or 400002008 or 400002012 or 400002013 or 400002014, _)
            => monster is not (407003980 or 407004030),
        (100003325, 100008824) => monster == 109015730,
        _ => true
    };
}

