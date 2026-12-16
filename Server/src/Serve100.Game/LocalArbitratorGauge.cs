using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ArbitratorGauge { get; init; }
}

/// <summary>
/// 110CN 均衡仲裁者（100003305）「仲裁者的天平」持久化与结算规则。
/// 数值严格对齐原生 PVF <c>Contents/2023/Arbitrator/Etc/Arbitrator.cos</c>：
/// - guide line value = 100（客户端 UI 100% 满格线，达到即触发保底与满格光效）
/// - max value = 200（允许溢出累积的最大储存上限）
/// - base rising value = 6，random rates = [0.9, 1.0, 1.2, 1.4]（单局稳定增加 5..8）
/// </summary>
public static class LocalArbitratorGaugeRules
{
    public const int GuideLine = 100;
    public const int Maximum = 200;
    public const int BaseRisingValue = 6;

    // 对应 Arbitrator.cos 中 base=6 与 random rates=[0.9, 1.0, 1.2, 1.4] 四舍五入后的单局增量。
    private static readonly int[] RisingStepTable = [5, 6, 7, 8];

    public static int Read(LocalGameplayProfile profile)
        => Math.Clamp(profile.ArbitratorGauge, 0, Maximum);

    public static bool IsFull(LocalGameplayProfile profile)
        => Read(profile) >= GuideLine;

    public static int ComputeGain(uint seed)
        => RisingStepTable[(int)(seed % (uint)RisingStepTable.Length)];

    public static LocalCharacter AdvanceOnClear(LocalCharacter character, uint seed)
    {
        int before = Read(character.Gameplay);
        int after = before >= GuideLine
            ? before - GuideLine
            : Math.Min(Maximum, before + ComputeGain(seed));
        return after == character.Gameplay.ArbitratorGauge
            ? character
            : character with { Gameplay = character.Gameplay with { ArbitratorGauge = after } };
    }

    /// <summary>柱子光效与出货共用同一套 PVF 累计阈值。</summary>
    public readonly record struct PillarOutcome(byte HellGrade, int BaseEpicCount, bool GuaranteedSsrBonus);

    public readonly record struct Thresholds(uint Double, uint Bonus, uint Single);

    public static PillarOutcome PlanPillarOutcome(uint seed, bool arbitratorPity, Thresholds rates)
    {
        uint roll = MixSeed(seed) % 10_000u;
        int baseEpicCount = roll < rates.Double
            ? 2
            : roll < rates.Single
                ? 1
                : 0;
        bool guaranteedSsrBonus = !arbitratorPity && roll >= rates.Double && roll < rates.Bonus;
        byte hellGrade = arbitratorPity || roll < rates.Bonus
            ? (byte)6
            : roll < rates.Single
                ? (byte)3
                : (byte)0;
        return new(hellGrade, baseEpicCount, guaranteedSsrBonus);
    }

    public static byte HellGrade(uint seed, bool arbitratorPity, Thresholds rates)
        => PlanPillarOutcome(seed, arbitratorPity, rates).HellGrade;

    private static uint MixSeed(uint seed)
    {
        uint x = seed ^ 0x9E3779B9u;
        x ^= x >> 16;
        x *= 0x85EBCA6Bu;
        x ^= x >> 13;
        x *= 0xC2B2AE35u;
        x ^= x >> 16;
        return x;
    }
}
