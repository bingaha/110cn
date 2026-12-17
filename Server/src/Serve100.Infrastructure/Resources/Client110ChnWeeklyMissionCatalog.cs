using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 110CN Script.pvf 的 etc/chn_weeklymissionsystem.etc 加载国服每周任务系统（EventId=2548）完整配置。
/// </summary>
public static class Client110ChnWeeklyMissionCatalog
{
    public const string ConfigPath = "etc/chn_weeklymissionsystem.etc";

    public static Client110ChnWeeklyMissionCatalogData Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        ArgumentNullException.ThrowIfNull(pvf);
        ArgumentNullException.ThrowIfNull(templates);

        string? text = TryReadText(pvf, ConfigPath);
        if (string.IsNullOrWhiteSpace(text))
            return Client110ChnWeeklyMissionCatalogData.Empty;

        var parsed = Parse(text);
        if (!parsed.IsEnabled)
            return parsed;
        if (pvf.BudgetPolicy.IsClient110)
            parsed = BindDungeonIndex(parsed, pvf.ReadIndex("dungeon", pvf.BudgetPolicy.MaxListBytes));

        // 预加载全部任务奖励礼盒模板
        var rewardIds = new HashSet<uint>();
        foreach (var mission in parsed.Missions.Values)
        {
            if (mission.RewardItemId > 0)
                rewardIds.Add(mission.RewardItemId);
        }

        var templateMap = ImmutableDictionary.CreateBuilder<uint, LocalItemTemplate>();
        if (rewardIds.Count > 0)
        {
            templates.Prepare(rewardIds);
            foreach (uint id in rewardIds)
            {
                if (templates.Get(id) is { } tpl)
                    templateMap[id] = tpl;
            }
        }

        return parsed with { RewardTemplates = templateMap.ToImmutable() };
    }

    internal static Client110ChnWeeklyMissionCatalogData BindDungeonIndex(
        Client110ChnWeeklyMissionCatalogData catalog, ResourceIndex dungeons)
    {
        var removed = LocalDungeonCatalog.RetiredDungeonIds(dungeons);
        if (removed.IsEmpty) return catalog;
        return catalog with
        {
            RetiredDungeonIds = removed,
            DungeonTypesById = catalog.DungeonTypesById.RemoveRange(removed),
            ProperDungeonIds = catalog.ProperDungeonIds.Except(removed)
        };
    }

    public static Client110ChnWeeklyMissionCatalogData Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Client110ChnWeeklyMissionCatalogData.Empty;

        int limitLevel = ReadSingleInt(text, "limit level", 96);
        ushort openQuestId = checked((ushort)Math.Clamp(ReadSingleInt(text, "open quest index", 8734), 0, ushort.MaxValue));

        var missions = ImmutableDictionary.CreateBuilder<int, Client110ChnWeeklyMissionDefinition>();
        foreach (Match m in Regex.Matches(text, @"\[mission data table\](.*?)\[/mission data table\]",
                     RegexOptions.Singleline | RegexOptions.CultureInvariant))
        {
            string block = m.Groups[1].Value;
            int id = ReadSingleInt(block, "id", 0);
            if (id <= 0)
                continue;
            int type = ReadSingleInt(block, "type", 0);
            int value = ReadSingleInt(block, "value", 0);
            int clearTarget = Math.Max(1, ReadSingleInt(block, "clear", 1));

            var valueList = ImmutableArray.CreateBuilder<uint>();
            string valueListBlock = ReadTagBlock(block, "value list");
            if (!string.IsNullOrEmpty(valueListBlock))
            {
                foreach (Match num in Regex.Matches(valueListBlock, @"\d+", RegexOptions.CultureInvariant))
                {
                    if (uint.TryParse(num.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint v) && v > 0)
                        valueList.Add(v);
                }
            }

            var dungeonTypes = ImmutableArray.CreateBuilder<string>();
            string dungeonTypeBlock = ReadTagBlock(block, "dungeon type");
            if (!string.IsNullOrEmpty(dungeonTypeBlock))
            {
                foreach (Match dt in Regex.Matches(dungeonTypeBlock, @"`([^`]+)`", RegexOptions.CultureInvariant))
                {
                    string s = dt.Groups[1].Value.Trim();
                    if (!string.IsNullOrEmpty(s))
                        dungeonTypes.Add(s);
                }
            }

            uint rewardItemId = 0;
            uint rewardCount = 0;
            var rewardMatch = Regex.Match(block, @"\[reward\]\s*(\d+)\s+(\d+)", RegexOptions.CultureInvariant);
            if (rewardMatch.Success)
            {
                rewardItemId = uint.Parse(rewardMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                rewardCount = uint.Parse(rewardMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            }

            missions[id] = new Client110ChnWeeklyMissionDefinition(
                Id: id,
                Type: type,
                Value: value,
                ValueList: valueList.ToImmutable(),
                DungeonTypes: dungeonTypes.ToImmutable(),
                ClearTarget: clearTarget,
                RewardItemId: rewardItemId,
                RewardCount: rewardCount);
        }

        var categories = ImmutableDictionary.CreateBuilder<int, Client110ChnWeeklyMissionCategory>();
        foreach (Match cm in Regex.Matches(text, @"\[mission category\](.*?)\[/mission category\]",
                     RegexOptions.Singleline | RegexOptions.CultureInvariant))
        {
            string block = cm.Groups[1].Value;
            var headNum = Regex.Match(block, @"^\s*(\d+)", RegexOptions.CultureInvariant);
            if (!headNum.Success)
                continue;
            int catId = int.Parse(headNum.Groups[1].Value, CultureInfo.InvariantCulture);
            if (catId <= 0)
                continue;

            var groups = ImmutableDictionary.CreateBuilder<int, ImmutableArray<int>>();
            foreach (Match gm in Regex.Matches(block, @"\[select group\]\s*(\d+)\s*\[mission id\](.*?)\[/mission id\]",
                         RegexOptions.Singleline | RegexOptions.CultureInvariant))
            {
                int groupId = int.Parse(gm.Groups[1].Value, CultureInfo.InvariantCulture);
                var ids = ImmutableArray.CreateBuilder<int>();
                foreach (Match num in Regex.Matches(gm.Groups[2].Value, @"\d+", RegexOptions.CultureInvariant))
                {
                    int mid = int.Parse(num.Value, CultureInfo.InvariantCulture);
                    if (mid > 0)
                        ids.Add(mid);
                }
                if (groupId > 0 && ids.Count > 0)
                    groups[groupId] = ids.ToImmutable();
            }

            if (groups.Count > 0)
                categories[catId] = new Client110ChnWeeklyMissionCategory(catId, groups.ToImmutable());
        }

        return new Client110ChnWeeklyMissionCatalogData(
            LimitLevel: limitLevel,
            OpenQuestId: openQuestId,
            Missions: missions.ToImmutable(),
            Categories: categories.ToImmutable(),
            RewardTemplates: ImmutableDictionary<uint, LocalItemTemplate>.Empty,
            DungeonTypesById: BuildDefaultDungeonTypesById(),
            ProperDungeonIds: BuildDefaultProperDungeonIds());
    }

    private static ImmutableDictionary<uint, ImmutableHashSet<string>> BuildDefaultDungeonTypesById()
    {
        var map = new Dictionary<uint, HashSet<string>>();
        void Add(string type, params uint[] ids)
        {
            foreach (uint id in ids)
            {
                if (!map.TryGetValue(id, out var set))
                    map[id] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(type);
            }
        }

        // 100 级日常 / 特殊 / 挑战 / 团本 / 塔类副本真实 ID 映射（与 Script.pvf [dungeon type] 一致）
        Add("place of gent", 100000002u, 100000199u);
        Add("operation hope dungeon", 8523u, 8524u, 8525u, 8526u);
        Add("evildom war dungeon", 5401u, 5416u, 5422u, 5436u, 100002670u);
        Add("tower of dazzlement", 7601u, 7602u, 7603u, 7604u, 7605u, 7606u, 7607u);
        Add("land of memory", 100000176u, 100000209u);
        Add("mine of abyss", 100000177u, 100000210u);
        Add("oculus dungeon", 400000389u, 100000007u, 100000213u, 100002669u);
        Add("fiend war", 291100339u, 291100340u);
        Add("prey", 4988u, 4989u);
        Add("abaddon for the imprisoned", 100000159u, 100000160u, 100000161u);
        Add("storm lane dungeon", 100000003u);
        Add("dark dimension", 9650u);
        Add("crypt of pain dungeon", 100000178u, 100000211u);
        Add("dark temple dungeon", 100000179u, 100000212u);
        Add("world boss dark dimension dungeon", 9651u);
        Add("siroco", 100000231u, 100000387u, 100000388u, 100000516u, 100000517u);
        Add("Mt range of exile", 100000386u, 100000381u, 100002668u);

        // 红玉的诅咒 1~60 层
        foreach (uint id in LocalRubyCurse.Ids)
            Add("curse of bloodyfruit dungeon", id);

        var result = ImmutableDictionary.CreateBuilder<uint, ImmutableHashSet<string>>();
        foreach (var (id, set) in map)
            result[id] = set.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
        return result.ToImmutable();
    }

    private static ImmutableHashSet<uint> BuildDefaultProperDungeonIds()
    {
        var set = ImmutableHashSet.CreateBuilder<uint>();
        // 100 级推荐地下城
        uint[] proper100 =
        [
            100000002u, 100000003u, 100000176u, 100000177u, 100000178u, 100000179u,
            100000180u, 100000181u, 100000199u, 100000209u, 100000210u, 100000211u,
            100000212u, 100000214u, 100000215u, 100000522u, 100000523u, 100000524u, 100000525u
        ];
        foreach (uint id in proper100) set.Add(id);

        // 110 级普通/扩展/高级推荐地下城（确保 110 级角色日常刷图可正常推进“推荐地下城 22 次”任务）
        foreach (uint id in LocalDungeonCatalog.Client110MainMissionNormalIds) set.Add(id);
        foreach (int id in LocalDungeonCatalog.Client110MainMissionProperExtras) if (id > 0) set.Add((uint)id);
        foreach (uint id in LocalDungeonCatalog.Client110MainMissionAdvancedIds) set.Add(id);
        foreach (int id in LocalDungeonCatalog.Client110MainMissionAdvancedCompletions) if (id > 0) set.Add((uint)id);

        return set.ToImmutable();
    }

    private static string? TryReadText(PvfResourceProvider pvf, string path)
    {
        try
        {
            return pvf.ReadText(path, pvf.BudgetPolicy.MaxScriptBytes);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static int ReadSingleInt(string text, string tag, int fallback)
    {
        var m = Regex.Match(text, $@"\[{Regex.Escape(tag)}\]\s*(-?\d+)", RegexOptions.CultureInvariant);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v
            : fallback;
    }

    private static string ReadTagBlock(string text, string tag)
    {
        var m = Regex.Match(text, $@"\[{Regex.Escape(tag)}\](.*?)\[/{Regex.Escape(tag)}\]",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        return m.Success ? m.Groups[1].Value : string.Empty;
    }
}
