using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>PVF 中独立于 dungeonspecialreward 的条件奖励。启动时冻结数据，结算只传入本局事实和随机源。</summary>
public sealed class Client110AdvancedBonuses
{
    public const string Path = "etc/economy1215/clear.etc";
    private enum Trigger { Always, Enhanced, Ordinary, Mission, Volt }
    private sealed record Entry(uint Item, uint Weight, uint Count, uint PerBoss);
    private sealed record Pool(Trigger When, uint Chance, int Rolls, LocalClient110OptionLevelRule? Rule,
        Entry[] Entries, uint Total);

    private readonly Dictionary<uint, (uint Id, uint Count)> _forest = [];
    private readonly Dictionary<(uint, int), List<Pool>> _pools = [];

    public static Client110AdvancedBonuses Load(PvfResourceProvider provider, LocalPvfItemTemplates templates)
    {
        if (ReadOverrides(provider) is not { } text) return new Client110AdvancedBonuses();
        var rules = new Client110AdvancedBonuses(text);
        var ids = rules._forest.Values.Select(x => x.Id)
            .Concat(rules._pools.Values.SelectMany(x => x).SelectMany(x => x.Entries)
                .Select(x => x.Item).Where(id => id != 0)).Distinct().ToArray();
        templates.Prepare(ids);
        foreach (uint id in ids)
            if (templates.Get(id) is not { } template || !LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException($"{Path}: missing reward template {id}");
        foreach (var (id, count) in rules._forest.Values)
            if (templates.Get(id) is not { Kind: LocalItemKind.Stackable } box || count > box.StackLimit)
                throw new InvalidDataException($"{Path}: invalid forest box {id} x {count}");
        return rules;
    }

    internal static string? ReadOverrides(PvfResourceProvider provider)
    {
        try { return provider.ReadText(Path, provider.BudgetPolicy.MaxCommerceTextBytes); }
        catch (FileNotFoundException ex) when (ex.FileName == Path) { return null; }
    }

    private Client110AdvancedBonuses() { }
    public bool HasForestRewards => _forest.Count != 0;

    public Client110AdvancedBonuses(string text)
    {
        foreach (string block in LocalGameplayResourceText.Blocks(text, "forest"))
        {
            var v = Numbers(block);
            if (v.Length != 3 || v[1] <= 0 || v[2] <= 0 || !_forest.TryAdd((uint)v[0], ((uint)v[1], (uint)v[2])))
                throw new InvalidDataException($"{Path}: invalid forest reward {block}");
        }
        if (_forest.Count != 2 || !_forest.ContainsKey(Client110AdvancedClearCards.UnknownForestNormalDungeonId)
            || !_forest.ContainsKey(Client110AdvancedClearCards.UnknownForestEvilDungeonId))
            throw new InvalidDataException($"{Path}: missing forest dungeon");

        foreach (string block in LocalGameplayResourceText.Blocks(text, "pool"))
        {
            var v = Numbers(block);
            if (v.Length < 12 || (v.Length - 8) % 4 != 0 || !Client110AdvancedClearCards.SupportsClearCards((uint)v[0])
                || v[1] is < 0 or > 2 || !Enum.IsDefined((Trigger)v[2]) || v[3] is < 0 or > 10000
                || v[4] is < 1 or > 126 || v[5] < 0 || v[6] < 0 || v[7] < 0)
                throw new InvalidDataException($"{Path}: invalid pool {block}");
            var entries = new List<Entry>();
            for (int i = 8; i < v.Length; i += 4)
            {
                if (v[i] < 0 || v[i+1] <= 0 || v[i+2] is < 1 or > ushort.MaxValue || v[i+3] < 0 ||
                    (v[i] == 0 && (v[i+2] != 1 || v[i+3] != 0)))
                    throw new InvalidDataException($"{Path}: invalid entry {block}");
                entries.Add(new((uint)v[i], (uint)v[i+1], (uint)v[i+2], (uint)v[i+3]));
            }
            var key = ((uint)v[0], v[1]);
            if (!_pools.TryGetValue(key, out var list)) _pools.Add(key, list = []);
            list.Add(new((Trigger)v[2], (uint)v[3], v[4], v[5] == 0 ? null : new(v[5], v[6], v[7]),
                entries.ToArray(), checked((uint)entries.Sum(x => (long)x.Weight))));
            if (list.Sum(x => x.Rolls) > 126)
                throw new InvalidDataException($"{Path}: too many bonus rolls for {key}");
        }
    }

    private static int[] Numbers(string block) => block.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(x => int.TryParse(x, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out int n) ? n : throw new InvalidDataException($"{Path}: expected integer, got {x}")).ToArray();

    public (uint Id, uint Count) Forest(uint dungeon) => _forest[dungeon];

    public (uint Id, uint Count)? MissionPreview(uint dungeon, int tier)
    {
        // 只展示确定的任务奖励，随机池由翻牌统一抽取。
        if (!_pools.TryGetValue((dungeon, tier), out var pools)) return null;
        foreach (var pool in pools)
            if (pool is { When: Trigger.Mission, Chance: 10000, Entries: [{ Item: > 0, PerBoss: 0 } entry] })
                return (entry.Item, checked(entry.Count * (uint)pool.Rolls));
        return null;
    }

    public IEnumerable<Client110FlipItem> Draw(uint dungeon, int tier, bool enhanced, bool mission, bool volt,
        uint bosses, Func<uint,uint> draw, Func<uint> epic)
    {
        if (!_pools.TryGetValue((dungeon, tier), out var pools)) yield break;
        foreach (var pool in pools)
        {
            bool eligible = pool.When switch
            {
                Trigger.Enhanced => enhanced,
                Trigger.Ordinary => !enhanced,
                Trigger.Mission => mission,
                Trigger.Volt => volt,
                _ => true
            };
            if (!eligible) continue;
            for (int roll = 0; roll < pool.Rolls; roll++)
            {
                if (draw(10000) >= pool.Chance) continue;
                uint pick = draw(pool.Total);
                foreach (var entry in pool.Entries)
                {
                    if (pick < entry.Weight)
                    {
                        ushort count = checked((ushort)(entry.Count + entry.PerBoss * bosses));
                        yield return new(entry.Item == 0 ? epic() : entry.Item, count, 0, pool.Rule);
                        break;
                    }
                    pick -= entry.Weight;
                }
            }
        }
    }
}
