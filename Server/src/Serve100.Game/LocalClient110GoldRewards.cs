using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

/// <summary>从副本定义取得 PVF 金币系数。地面和翻牌共用同一份进图配置。</summary>
public static class LocalClient110GoldRewards
{
    public const string GroundPolicy = "LocalClient110Gold/pvf/v3";
    public const string CardPolicy = "LocalClient110CardGold/pvf/v3";

    public static ImmutableArray<LocalDungeonDropReward> GoldRewards(
        LocalDungeonState run,
        ImmutableArray<LocalDungeonDropReward> rewards)
    {
        uint multiplier = run.Definition?.GoldRewardFactor ?? 1u;
        if (multiplier <= 1u || rewards.IsDefaultOrEmpty || !rewards.Any(reward => reward.IsGold && reward.Gold > 0))
            return rewards;
        return rewards.Select(reward =>
        {
            if (!reward.IsGold || reward.Gold == 0)
                return reward;
            if (reward.Gold > uint.MaxValue / multiplier)
                throw new InvalidDataException("Client110 gold reward exceeds its supported amount");
            return reward with { Gold = reward.Gold * multiplier };
        }).ToImmutableArray();
    }

    public static LocalDungeonCardRewardPlan? Apply(LocalDungeonState run, LocalDungeonCardRewardPlan? reward)
    {
        uint multiplier = run.Definition?.GoldRewardFactor ?? 1u;
        if (reward is null || multiplier <= 1u || reward.Gold == 0)
            return reward;
        LocalDungeonSettlementRules.ValidateFreePlan(reward);
        return reward with { Gold = Scale(reward.Gold, multiplier), ResourceHash = Hash(reward.ResourceHash, multiplier) };
    }

    public static LocalDungeonPaidCardRewardPlan? Apply(LocalDungeonState run, LocalDungeonPaidCardRewardPlan? reward)
    {
        uint multiplier = run.Definition?.GoldRewardFactor ?? 1u;
        if (reward is null || multiplier <= 1u || reward.Gold == 0)
            return reward;
        LocalDungeonSettlementRules.ValidatePaidPlan(reward);
        return reward with { Gold = Scale(reward.Gold, multiplier), ResourceHash = Hash(reward.ResourceHash, multiplier) };
    }

    private static uint Scale(uint value, uint multiplier)
    {
        if (value > uint.MaxValue / multiplier)
            throw new InvalidDataException("Client110 card gold exceeds its supported amount");
        return value * multiplier;
    }

    private static string Hash(string source, uint multiplier)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{CardPolicy}:x{multiplier}\n{source}")));
}
