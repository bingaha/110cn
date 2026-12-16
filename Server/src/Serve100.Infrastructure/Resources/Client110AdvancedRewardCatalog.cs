using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>高级地下城普通通关池。基础渠道在结算时展开，神界独立翻牌渠道直接发箱。</summary>
public sealed class Client110AdvancedRewardCatalog
{
    private readonly Dictionary<(uint Dungeon, int Tier, int Channel), LocalGiftBoxRandomEntry[]> _pools = new();
    private readonly Client110RewardBoxes _boxes;

    public Client110AdvancedRewardCatalog(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        var resources = new CommerceResourceTexts(pvf);
        var table = LocalGameplayResourceText.Section(resources.Text("etc/dungeonspecialreward.etc"), "dungeon special reward add");
        var sections = LocalGameplayResourceText.Blocks(table, "dungeon");
        Load(Client110AdvancedClearCards.NoblesseSemiDungeonId);
        Load(Client110AdvancedClearCards.DcodDungeonId);
        Load(Client110AdvancedClearCards.MeisterPhase2DungeonId);
        Load(Client110AdvancedClearCards.WhiteCloudValleyDungeonId);
        Load(Client110AdvancedClearCards.SolidarisDungeonId);

        _boxes = new(resources, templates, _pools.Where(p => p.Key.Channel == 0).SelectMany(p => p.Value));
        var direct = _pools.Where(p => p.Key.Channel == 1000).SelectMany(p => p.Value)
            .Select(entry => entry.Reward).ToArray();
        templates.Prepare(direct.Select(item => item.TemplateId).ToHashSet());
        foreach (var item in direct)
            if (templates.Get(item.TemplateId) is not { Kind: LocalItemKind.Stackable } stack ||
                (item.Count > 1 && item.Count > stack.StackLimit))
                throw new InvalidDataException($"Invalid advanced clear reward {item.TemplateId} x {item.Count}");

        void Load(uint dungeon)
        {
            var section = sections.Single(s => s.TrimStart().StartsWith(dungeon + "\t", StringComparison.Ordinal)
                || s.TrimStart().StartsWith(dungeon + " ", StringComparison.Ordinal));
            var values = LocalGameplayResourceText.Integers(section);
            var rows = new Dictionary<(int Tier, int Channel), List<LocalGiftBoxRandomEntry>>();
            for (int i = 4; i < values.Length;)
            {
                if (i + 6 > values.Length) throw new InvalidDataException($"Truncated reward row {dungeon}");
                int channel = values[i+1], tier = values[i+2], weight = values[i+3];
                int width = channel switch
                {
                    0 or 4 or 1000 => 6,
                    1 or 1001 => 7,
                    _ => throw new InvalidDataException($"Unknown reward channel {dungeon}/{channel}")
                };
                if (i + width > values.Length || tier is < 0 or > 2 || weight < 0)
                    throw new InvalidDataException($"Invalid reward row {dungeon}/{tier}");
                // 1、1001 含额外资格字段，4 为单独奖励渠道。
                if (channel is 0 or 1000 && weight > 0)
                {
                    int id = values[i], notice = values[i+4], count = values[i+5];
                    if (id <= 0 || notice is not (0 or 1) || count is < 1 or > ushort.MaxValue ||
                        (channel == 0 ? count != 1 : !DeliverBoxes(dungeon)))
                        throw new InvalidDataException($"Invalid reward {dungeon}/{tier}/{id}");
                    if (!rows.TryGetValue((tier, channel), out var pool))
                        rows.Add((tier, channel), pool = []);
                    pool.Add(new((uint)weight, new((uint)id, (uint)count, null) { Broadcast = notice == 1 }));
                }
                i += width;
            }

            for (int tier = 0; tier < 3; tier++)
            {
                Register(tier, 0);
                if (DeliverBoxes(dungeon)) Register(tier, 1000);
            }

            void Register(int tier, int channel)
            {
                if (!rows.TryGetValue((tier, channel), out var pool) || pool.Sum(e => (long)e.Weight) > uint.MaxValue)
                    throw new InvalidDataException($"Missing or oversized reward pool {dungeon}/{tier}/{channel}");
                _pools.Add((dungeon, tier, channel), pool.ToArray());
            }
        }
    }

    private static bool DeliverBoxes(uint dungeonId) => dungeonId is
        Client110AdvancedClearCards.WhiteCloudValleyDungeonId or Client110AdvancedClearCards.SolidarisDungeonId;

    public Client110FlipItem[] Draw(uint dungeonId, int tier, byte job, byte grow, Func<uint,uint> draw)
    {
        LocalGiftBoxReward Pick(int channel) =>
            Client110VirtualItemResolver.Pick(_pools[(dungeonId, tier, channel)], draw);
        static Client110FlipItem Direct(LocalGiftBoxReward item) =>
            new(item.TemplateId, checked((ushort)item.Count), item.Broadcast ? (byte)1 : (byte)0, item.OptionLevelRule);
        var basic = _boxes.Draw(Pick(0), job, grow, draw);
        return DeliverBoxes(dungeonId)
            ? [.. basic, Direct(Pick(1000))]
            : basic;
    }
}
