using System.Collections.Immutable;

namespace Serve100.Game;

public enum Client110ReturnLayout { DailyAndThreeMilestones, SixMilestonesWithoutDaily }

public sealed record Client110ReturnMission(int Id, string Type, int Level, int Count,
    ImmutableArray<int> Conditions, ImmutableArray<LocalAssetGrant> Rewards, bool Daily)
{
    public int Condition => Conditions.IsDefaultOrEmpty ? 0 : Conditions[0];
    public uint GuildCoins { get; init; }
}

public sealed record Client110ReturnCatalog(long BenefitSeconds,
    ImmutableDictionary<int, Client110ReturnMission> Missions,
    ImmutableArray<LocalAssetGrant> Welcome,
    ImmutableDictionary<int, ImmutableArray<LocalAssetGrant>> Accumulated)
{
    public string ResourceHash { get; init; } = "";
    public bool Newbie { get; init; }
    public Client110ReturnLayout Layout { get; init; }
    public Func<LocalAccountSnapshot, LocalAssetsSnapshot, uint>? FameResolver { get; init; }
}
