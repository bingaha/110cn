using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 110CN 地下城 105 级史诗装备掉落目录（从 PVF 读取数量、概率及天平档位）。
/// 110 版本中 105/110 史诗装备不再使用传统 [creation rate]，而是由地下城
/// [difficulty dropitem group list] 及图鉴来源（etc/itemdictionary/customroutingway.etc）驱动。
/// 启动阶段从真实 110CN PVF 只读提取并缓存合法模板，Roll 阶段纯内存确定性抽取。
/// </summary>
public sealed partial class LocalClient110EpicDropCatalog
{
    public const string Policy = "Client110EpicDrops/v10;pvf-special-drop-table";
    public const uint DarkEyeBatteryTemplateId = 10333178u;          // 黑暗之眼储能器
    public const uint EfficientDarkEyeBatteryTemplateId = 10333179u; // 高效黑暗之眼储能器（账号绑定）
    public const uint DimMistTemplateId = 10344910u;                 // 稀薄迷雾（无法交易）
    public const uint RefinedMistTemplateId = 10344911u;             // 精制迷雾（账号绑定）
    public const uint MistCoreTemplateId = 10345004u;                // 雾核
    public const uint CondensedMistCoreTemplateId = 10345005u;       // 浓缩雾核（账号绑定）
    public const uint FlawlessMistCoreTemplateId = 10345006u;        // 无瑕的雾核（可交易）
    public const uint DimensionalStormFragmentTemplateId = 10343719u;// 次元风暴碎片（可交易）
    public const uint BerylTemplateId = 10327281u;                   // 炉岩核（无法交易）
    public const uint HarmoniousCrystalTemplateId = 10327282u;       // 协调结晶体（无法交易）
    public const uint GoldenBerylTemplateId = 10327283u;             // 金绿柱石（账号绑定）
    public const uint UntradableGoldenBerylTemplateId = 10334795u;   // [无法交易]金绿柱石
    public const uint CondensedBerylTemplateId = 10327284u;          // 浓缩炉岩核（账号绑定）
    public const uint ShiningHarmoniousCrystalTemplateId = 10327285u;// 闪耀的协调结晶体（账号绑定）
    public const uint WarpedDimensionCubeTemplateId = 10336286u;     // 扭曲的次元晶体（GROUP 20301）
    public const uint MutatedDimensionCubeTemplateId = 10342932u;    // 变异的次元晶体（GROUP 20301）
    public const uint ClearMistCrystal1LockTemplateId = 10342929u;   // 清澈的迷雾晶体 (1锁定)（GROUP 20301）
    public const uint MistCoreBox400TemplateId = 10345053u;          // 雾核礼盒 (400个)（GROUP 20301）
    public const uint WhiteSeaLegendCardBookTemplateId = 10345055u;  // 白海传说卡片册（GROUP 20301）
    public const uint MistGearTicketStartId = 490033220u;            // 55 张真实 PVF 小百变兑换券起止 ID
    public const uint MistGearTicketEndId = 490033274u;
    public const uint MistGearPartTemplateId = 10344903u;            // 星辰百变部件（分解小百变返还）

    private const int StormCastleRareArtifactGroupId = 10047;
    private const int StormCastleUniqueArtifactGroupId = 10045;
    private const int StormWrathGrowthEpicGroupId = 5003;
    private const int ArbitratorEpicGroupId = 20300;
    private const int ArbitratorLegendGroupId = 4;
    private const int ArbitratorUniqueGroupId = 3;
    private const uint ProbabilityDenominator = 10_000;

    private static bool IsNoblesseSemiLord(uint dungeonId, uint monsterCode)
        => dungeonId == 100003315u && monsterCode is 109015863u or 109015852u or 109015854u or 109015861u;

    private static bool IsWeeklyAdvancedDungeon(uint dungeonId) => dungeonId is
        400001561u or 400001392u // 机械七战神实验室 1/2 阶段
        or 100002627u            // 毁坏的寂静城
        or 100003315u            // 贵族机要：暮色
        or 400001978u            // 贵族机要（最终 Boss）
        or 100003312u            // 白云溪谷
        or 100003318u;           // 索利达里斯

    private static bool IsSeonNormalDungeon(uint dungeonId) => dungeonId is >= 100003306u and <= 100003311u;

    private static bool IsSeonAdvancedDungeon(uint dungeonId) => dungeonId is 100003312u or 100003318u;

    private static readonly string[] CustomEpicPrefixes =
    [
        "蓝灵绿玉",
        "恩特精灵",
        "森林之魔女",
        "深潜迷航",
        "海湾侠踪"
    ];

    private static readonly string[] FusionNamePrefixes =
    [
        "火龙 :", "真龙 :", "黑龙 :", "金龙 :", "天界联合军 :",
        "深渊结集 :", "灵魂拘束 :", "卓越 :", "光辉 :", "罪恶支配 :",
        "冰花 :", "暴怒 :", "猎食 :", "灵通 :", "雷光 :",
        "孤岛 :", "监视 :", "怪异 :", "斗志 :", "无信 :", "烈炎 :", "因果毁灭 :", "幽暗 :",
        "焚烬龙焰 :"
    ];

    private static readonly string[] ExcludedNonDropPrefixes =
    [
        "成长的冒险家",
        "先驱者的",
        "寂灭之信",
        "冰封之御",
        "怒战之意"
    ];

    private static readonly Regex PlaceholderNameRegex = new(
        @"^(?:(?:name|item|equip|weapon|dummy|test)_?\d+|[\x00-\x7F]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PlaceholderExplainRegex = new(
        @"\b(?:buff_)?(?:basic|detail)_explain_\d+\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private sealed record CachedPool(
        ImmutableArray<uint> FixedIds,
        ImmutableArray<uint> CustomIds,
        ImmutableDictionary<uint, ImmutableArray<uint>> DungeonIds,
        ImmutableArray<uint> StormCastleRareArtifactIds,
        ImmutableArray<uint> StormCastleUniqueArtifactIds,
        ImmutableArray<uint> ArbitratorCustomEpicIds,
        ImmutableArray<uint> ArbitratorWeaponEpicIds,
        ImmutableArray<uint> ArbitratorLegendIds,
        ImmutableArray<uint> ArbitratorUniqueIds);

    public sealed record ArbitratorDropTemplates(
        LocalItemTemplate? WarpedDimensionCube = null,
        LocalItemTemplate? MutatedDimensionCube = null,
        LocalItemTemplate? ClearMistCrystal1Lock = null,
        LocalItemTemplate? MistCoreBox400 = null,
        LocalItemTemplate? WhiteSeaLegendCardBook = null,
        ImmutableArray<LocalItemTemplate> CustomEpics = default,
        ImmutableArray<LocalItemTemplate> WeaponEpics = default,
        ImmutableArray<LocalItemTemplate> Legends = default,
        ImmutableArray<LocalItemTemplate> Uniques = default);

    public sealed record StormDropTemplates(
        LocalItemTemplate? DimensionalStormFragment = null,
        LocalItemTemplate? Beryl = null,
        LocalItemTemplate? HarmoniousCrystal = null,
        LocalItemTemplate? GoldenBeryl = null,
        LocalItemTemplate? UntradableGoldenBeryl = null,
        LocalItemTemplate? CondensedBeryl = null,
        LocalItemTemplate? ShiningHarmoniousCrystal = null,
        LocalItemTemplate? CondensedMistCore = null,
        LocalItemTemplate? FlawlessMistCore = null,
        ImmutableArray<LocalSpecialTemplate> StormCastleRareArtifacts = default,
        ImmutableArray<LocalSpecialTemplate> StormCastleUniqueArtifacts = default);

    private readonly ImmutableArray<LocalItemTemplate> _fixedEpics;
    private readonly ImmutableArray<LocalItemTemplate> _customEpics;
    private readonly ImmutableDictionary<uint, ImmutableArray<LocalItemTemplate>> _dungeonEpics;
    private readonly LocalItemTemplate? _dimMist;
    private readonly LocalItemTemplate? _refinedMist;
    private readonly LocalItemTemplate? _mistCore;
    private readonly ImmutableArray<LocalItemTemplate> _mistGearTickets;
    private readonly StormDropTemplates _storm;
    private readonly ArbitratorDropTemplates _arbitrator;

    public string Hash { get; }
    public int FixedEpicCount => _fixedEpics.Length;
    public int CustomEpicCount => _customEpics.Length;
    public int DungeonPoolCount => _dungeonEpics.Count;
    public int MistGearTicketCount => _mistGearTickets.Length;
    public int StormCastleRareArtifactCount => _storm.StormCastleRareArtifacts.IsDefault ? 0 : _storm.StormCastleRareArtifacts.Length;
    public int StormCastleUniqueArtifactCount => _storm.StormCastleUniqueArtifacts.IsDefault ? 0 : _storm.StormCastleUniqueArtifacts.Length;
    public int ArbitratorCustomEpicCount => _arbitrator.CustomEpics.IsDefault ? 0 : _arbitrator.CustomEpics.Length;
    public int ArbitratorWeaponEpicCount => _arbitrator.WeaponEpics.IsDefault ? 0 : _arbitrator.WeaponEpics.Length;
    public int ArbitratorLegendCount => _arbitrator.Legends.IsDefault ? 0 : _arbitrator.Legends.Length;
    public int ArbitratorUniqueCount => _arbitrator.Uniques.IsDefault ? 0 : _arbitrator.Uniques.Length;
    public bool HasDimMistTemplate => _dimMist is not null;
    public bool HasRefinedMistTemplate => _refinedMist is not null;
    public bool HasMistCoreTemplate => _mistCore is not null;

    private LocalClient110EpicDropCatalog(
        string hash,
        ImmutableArray<LocalItemTemplate> fixedEpics,
        ImmutableArray<LocalItemTemplate> customEpics,
        ImmutableDictionary<uint, ImmutableArray<LocalItemTemplate>> dungeonEpics,
        LocalItemTemplate? darkEyeBattery,
        LocalItemTemplate? efficientDarkEyeBattery,
        LocalItemTemplate? dimMist,
        LocalItemTemplate? refinedMist,
        LocalItemTemplate? mistCore,
        ImmutableArray<LocalItemTemplate> mistGearTickets,
        StormDropTemplates storm,
        ArbitratorDropTemplates arbitrator, DropSettings settings)
    {
        Hash = hash;
        _fixedEpics = fixedEpics;
        _customEpics = customEpics;
        _dungeonEpics = dungeonEpics;
        _settings = settings;
        _dimMist = dimMist;
        _refinedMist = refinedMist;
        _mistCore = mistCore;
        _mistGearTickets = mistGearTickets;
        _storm = storm;
        _arbitrator = arbitrator;
    }

    public static LocalClient110EpicDropCatalog Prepare(PvfResourceProvider resources, LocalPvfItemTemplates items,
        CancellationToken cancellationToken = default)
    {
        var settings = DropSettings.Parse(resources.ReadText(RulesPath, 128 * 1024));
        var cached = resources.Cached("client110-epic-drop-pool", "v5", () => ScanPvfPool(resources, cancellationToken));
        var mistTicketIds = Enumerable.Range(0, (int)(MistGearTicketEndId - MistGearTicketStartId + 1))
            .Select(offset => MistGearTicketStartId + (uint)offset);
        uint[] stormMaterialIds =
        [
            DimensionalStormFragmentTemplateId,
            BerylTemplateId,
            HarmoniousCrystalTemplateId,
            GoldenBerylTemplateId,
            UntradableGoldenBerylTemplateId,
            CondensedBerylTemplateId,
            ShiningHarmoniousCrystalTemplateId,
            CondensedMistCoreTemplateId,
            FlawlessMistCoreTemplateId
        ];
        uint[] arbitratorMaterialIds =
        [
            WarpedDimensionCubeTemplateId,
            MutatedDimensionCubeTemplateId,
            ClearMistCrystal1LockTemplateId,
            MistCoreBox400TemplateId,
            WhiteSeaLegendCardBookTemplateId
        ];
        var needed = cached.FixedIds.Concat(cached.CustomIds)
            .Concat(cached.DungeonIds.Values.SelectMany(ids => ids))
            .Concat(cached.ArbitratorCustomEpicIds)
            .Concat(cached.ArbitratorWeaponEpicIds)
            .Concat(cached.ArbitratorLegendIds)
            .Concat(cached.ArbitratorUniqueIds)
            .Append(DarkEyeBatteryTemplateId)
            .Append(EfficientDarkEyeBatteryTemplateId)
            .Append(DimMistTemplateId)
            .Append(RefinedMistTemplateId)
            .Append(MistCoreTemplateId)
            .Append(MistGearPartTemplateId)
            .Concat(stormMaterialIds)
            .Concat(arbitratorMaterialIds)
            .Concat(mistTicketIds)
            .Concat(settings.MaterialIds)
            .Distinct()
            .Order()
            .ToArray();
        if (needed.Length > 0)
            items.Prepare(needed);

        settings.Bind(items.Get, strict:true);
        var fixedTemplates = ResolveValidTemplates(cached.FixedIds, items);
        var customTemplates = ResolveValidTemplates(cached.CustomIds, items);
        var dungeonTemplates = ImmutableDictionary.CreateBuilder<uint, ImmutableArray<LocalItemTemplate>>();
        foreach (var pair in cached.DungeonIds.OrderBy(p => p.Key))
        {
            var resolved = ResolveValidTemplates(pair.Value, items);
            if (!resolved.IsEmpty)
                dungeonTemplates[pair.Key] = resolved;
        }
        var darkEye = ResolveSupportedMaterial(items.Get(DarkEyeBatteryTemplateId));
        var efficientDarkEye = ResolveSupportedMaterial(items.Get(EfficientDarkEyeBatteryTemplateId));
        var dimMist = ResolveSupportedMaterial(items.Get(DimMistTemplateId));
        var refinedMist = ResolveSupportedMaterial(items.Get(RefinedMistTemplateId));
        var mistCore = ResolveSupportedMaterial(items.Get(MistCoreTemplateId));
        var mistTickets = mistTicketIds
            .Select(items.Get)
            .Where(t => t is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(t))
            .Select(t => t!)
            .ToImmutableArray();
        var rareArtifacts = LoadPetArtifactTemplates(resources, cached.StormCastleRareArtifactIds);
        var uniqueArtifacts = LoadPetArtifactTemplates(resources, cached.StormCastleUniqueArtifactIds);
        var storm = new StormDropTemplates(
            DimensionalStormFragment: ResolveSupportedMaterial(items.Get(DimensionalStormFragmentTemplateId)),
            Beryl: ResolveSupportedMaterial(items.Get(BerylTemplateId)),
            HarmoniousCrystal: ResolveSupportedMaterial(items.Get(HarmoniousCrystalTemplateId)),
            GoldenBeryl: ResolveSupportedMaterial(items.Get(GoldenBerylTemplateId)),
            UntradableGoldenBeryl: ResolveSupportedMaterial(items.Get(UntradableGoldenBerylTemplateId)),
            CondensedBeryl: ResolveSupportedMaterial(items.Get(CondensedBerylTemplateId)),
            ShiningHarmoniousCrystal: ResolveSupportedMaterial(items.Get(ShiningHarmoniousCrystalTemplateId)),
            CondensedMistCore: ResolveSupportedMaterial(items.Get(CondensedMistCoreTemplateId)),
            FlawlessMistCore: ResolveSupportedMaterial(items.Get(FlawlessMistCoreTemplateId)),
            StormCastleRareArtifacts: rareArtifacts,
            StormCastleUniqueArtifacts: uniqueArtifacts);
        var arbitrator = new ArbitratorDropTemplates(
            WarpedDimensionCube: ResolveSupportedMaterial(items.Get(WarpedDimensionCubeTemplateId)),
            MutatedDimensionCube: ResolveSupportedMaterial(items.Get(MutatedDimensionCubeTemplateId)),
            ClearMistCrystal1Lock: ResolveSupportedMaterial(items.Get(ClearMistCrystal1LockTemplateId)),
            MistCoreBox400: ResolveSupportedMaterial(items.Get(MistCoreBox400TemplateId)),
            WhiteSeaLegendCardBook: ResolveSupportedMaterial(items.Get(WhiteSeaLegendCardBookTemplateId)),
            CustomEpics: ResolveValidTemplates(cached.ArbitratorCustomEpicIds, items),
            WeaponEpics: ResolveValidTemplates(cached.ArbitratorWeaponEpicIds, items),
            Legends: ResolveValidArbitratorBonusEquipment(cached.ArbitratorLegendIds, items),
            Uniques: ResolveValidArbitratorBonusEquipment(cached.ArbitratorUniqueIds, items));
        return Create(fixedTemplates, customTemplates, dungeonTemplates.ToImmutable(),
            darkEye, efficientDarkEye, dimMist, refinedMist, mistCore, mistTickets, storm, arbitrator, settings);
    }

    public static LocalClient110EpicDropCatalog Parse(
        string dropRules,
        IEnumerable<LocalItemTemplate> fixedEpics,
        IEnumerable<LocalItemTemplate> customEpics,
        IReadOnlyDictionary<uint, ImmutableArray<LocalItemTemplate>>? dungeonEpics = null,
        LocalItemTemplate? darkEyeBattery = null,
        LocalItemTemplate? efficientDarkEyeBattery = null,
        IEnumerable<LocalItemTemplate>? mistGearTickets = null,
        LocalItemTemplate? dimMist = null,
        LocalItemTemplate? refinedMist = null,
        LocalItemTemplate? mistCore = null,
        StormDropTemplates? storm = null,
        ArbitratorDropTemplates? arbitrator = null)
    {
        var fixedArr = fixedEpics.Where(IsSupportedEpic).DistinctBy(t => t.TemplateId).OrderBy(t => t.TemplateId).ToImmutableArray();
        var customArr = customEpics.Where(IsSupportedEpic).DistinctBy(t => t.TemplateId).OrderBy(t => t.TemplateId).ToImmutableArray();
        var dungeonMap = ImmutableDictionary.CreateBuilder<uint, ImmutableArray<LocalItemTemplate>>();
        if (dungeonEpics is not null)
        {
            foreach (var pair in dungeonEpics.OrderBy(p => p.Key))
            {
                var rows = pair.Value.Where(IsSupportedEpic).DistinctBy(t => t.TemplateId).OrderBy(t => t.TemplateId).ToImmutableArray();
                if (!rows.IsEmpty)
                    dungeonMap[pair.Key] = rows;
            }
        }
        var mistArr = mistGearTickets is null
            ? ImmutableArray<LocalItemTemplate>.Empty
            : mistGearTickets.Where(t => t is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(t))
                .DistinctBy(t => t.TemplateId).OrderBy(t => t.TemplateId).ToImmutableArray();
        var normalizedStorm = storm is null
            ? new StormDropTemplates(StormCastleRareArtifacts: [], StormCastleUniqueArtifacts: [])
            : new StormDropTemplates(
                DimensionalStormFragment: ResolveSupportedMaterial(storm.DimensionalStormFragment),
                Beryl: ResolveSupportedMaterial(storm.Beryl),
                HarmoniousCrystal: ResolveSupportedMaterial(storm.HarmoniousCrystal),
                GoldenBeryl: ResolveSupportedMaterial(storm.GoldenBeryl),
                UntradableGoldenBeryl: ResolveSupportedMaterial(storm.UntradableGoldenBeryl),
                CondensedBeryl: ResolveSupportedMaterial(storm.CondensedBeryl),
                ShiningHarmoniousCrystal: ResolveSupportedMaterial(storm.ShiningHarmoniousCrystal),
                CondensedMistCore: ResolveSupportedMaterial(storm.CondensedMistCore),
                FlawlessMistCore: ResolveSupportedMaterial(storm.FlawlessMistCore),
                StormCastleRareArtifacts: NormalizePetArtifacts(storm.StormCastleRareArtifacts),
                StormCastleUniqueArtifacts: NormalizePetArtifacts(storm.StormCastleUniqueArtifacts));
        var normalizedArbitrator = arbitrator is null
            ? new ArbitratorDropTemplates(CustomEpics: [], WeaponEpics: [], Legends: [], Uniques: [])
            : new ArbitratorDropTemplates(
                WarpedDimensionCube: ResolveSupportedMaterial(arbitrator.WarpedDimensionCube),
                MutatedDimensionCube: ResolveSupportedMaterial(arbitrator.MutatedDimensionCube),
                ClearMistCrystal1Lock: ResolveSupportedMaterial(arbitrator.ClearMistCrystal1Lock),
                MistCoreBox400: ResolveSupportedMaterial(arbitrator.MistCoreBox400),
                WhiteSeaLegendCardBook: ResolveSupportedMaterial(arbitrator.WhiteSeaLegendCardBook),
                CustomEpics: NormalizeEquipmentTemplates(arbitrator.CustomEpics, IsSupportedEpic),
                WeaponEpics: NormalizeEquipmentTemplates(arbitrator.WeaponEpics, IsSupportedEpic),
                Legends: NormalizeEquipmentTemplates(arbitrator.Legends, IsSupportedArbitratorBonusEquipment),
                Uniques: NormalizeEquipmentTemplates(arbitrator.Uniques, IsSupportedArbitratorBonusEquipment));
        var settings = DropSettings.Parse(dropRules);
        LocalItemTemplate?[] materials = [
            darkEyeBattery,efficientDarkEyeBattery,dimMist,refinedMist,mistCore,
            storm?.DimensionalStormFragment,storm?.Beryl,storm?.HarmoniousCrystal,storm?.GoldenBeryl,
            storm?.UntradableGoldenBeryl,storm?.CondensedBeryl,storm?.ShiningHarmoniousCrystal,storm?.CondensedMistCore,
            storm?.FlawlessMistCore,arbitrator?.WarpedDimensionCube,arbitrator?.MutatedDimensionCube,
            arbitrator?.ClearMistCrystal1Lock,arbitrator?.MistCoreBox400,arbitrator?.WhiteSeaLegendCardBook
        ];
        settings.Bind(id=>materials.FirstOrDefault(t=>t?.TemplateId==id), strict:false);
        return Create(fixedArr, customArr, dungeonMap.ToImmutable(),
            ResolveSupportedMaterial(darkEyeBattery),
            ResolveSupportedMaterial(efficientDarkEyeBattery),
            ResolveSupportedMaterial(dimMist),
            ResolveSupportedMaterial(refinedMist),
            ResolveSupportedMaterial(mistCore),
            mistArr,
            normalizedStorm,
            normalizedArbitrator, settings);
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(
        LocalDungeonState run,
        ushort actor,
        LocalDungeonMonster monster,
        bool isNamed,
        LocalDungeonEquipmentGenerationParameters? generation = null,
        bool arbitratorBalancePity = false)
    {
        if (run.RunId == Guid.Empty
            || run.Definition is not { DisableDrops: false } definition
            || !EligibleDungeon(definition)
            || !monster.BlocksRoom
            || monster.Dummy
            || monster.AiScriptIndex is not null
            || monster.HellPhase != 0 && !LocalDungeonCombatRules.IsArbitratorDropDummy(definition, monster))
        {
            return [];
        }

        // 风暴幽城（400002192 普通 / 400002193 冒险）严格按 PVF [difficulty dropitem group list] 产出：
        // 不掉落 105 史诗，只产出对应难度的专属材料与冒险级稀有/神器宠物装备。
        if (LocalDungeonCatalog.IsStormCastleDungeon(definition.Id))
            return RollStormCastle(run, actor, monster, definition);

        bool isArbitratorPillar = LocalDungeonCombatRules.IsArbitratorDropDummy(definition, monster);
        if (isArbitratorPillar)
            return RollArbitratorPillar(run, actor, monster, generation, arbitratorBalancePity);

        if (_fixedEpics.IsEmpty && _customEpics.IsEmpty)
            return [];

        int difficulty = Math.Clamp((int)definition.Difficulty, 0, 4);
        bool isBoss = monster.Type == 3;
        bool isElite = !isBoss && (monster.Type is 1 or 2 || isNamed);
        bool isAdvancedBoss = isBoss && IsWeeklyAdvancedDungeon(definition.Id);
        bool isNoblesseSemiLord = !isBoss && IsNoblesseSemiLord(definition.Id, monster.Code);
        if (Client110AdvancedClearCards.IsBossOnlyDropDungeon(definition.Id) && !isBoss && !isNoblesseSemiLord)
            return [];
        bool isStormWrathBoss = isBoss && LocalDungeonCatalog.IsStormWrathDungeon(definition.Id);

        var random = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, Hash);
        string rate = isAdvancedBoss ? "advanced" : isNoblesseSemiLord ? "twilight" :
            isStormWrathBoss ? "wrath" : isBoss ? "boss" : isElite ? "elite" : "normal";
        uint effectiveChance = _settings.Rate(rate,difficulty);

        int guaranteed = (int)(effectiveChance / ProbabilityDenominator);
        uint remainder = effectiveChance % ProbabilityDenominator;
        int dropCount = guaranteed + (remainder > 0 && random.Next(ProbabilityDenominator) < remainder ? 1 : 0);
        dropCount = Math.Clamp(dropCount, 0, 4);

        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(dropCount + 2);
        if (dropCount > 0)
        {
            var initialDurability = generation is { DamagedEquipmentRatio: < 100 }
                ? new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, generation.BindInitialDurability(Hash))
                : null;
            var qualityRandom = generation is not null
                ? new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, generation.Hash)
                : null;

            bool hasDungeonPool = _dungeonEpics.TryGetValue(definition.Id, out var dungeonPool) && !dungeonPool.IsEmpty;
            for (int i = 0; i < dropCount; i++)
            {
                var template = PickTemplate(random, difficulty, hasDungeonPool ? dungeonPool : []);
                if (template is null)
                    continue;
                rewards.Add(CreateEquipmentDrop(template, generation, initialDurability, qualityRandom, random));
            }
        }

        if (isBoss)
        {
            string? scene = definition.Id switch
            {
                400001561u or 400001392u or 100002627u => "advanced",
                100003305u or 100003395u => "abyss",
                _ when isStormWrathBoss => "wrath",
                _ when IsSeonAdvancedDungeon(definition.Id) => "seon_boss",
                _ when IsSeonNormalDungeon(definition.Id) => "seon",
                _ when !isAdvancedBoss => "normal",
                _ => null
            };
            if(scene!=null) _settings.Roll(scene,difficulty,random,rewards);
            _settings.Roll(definition.Id.ToString(CultureInfo.InvariantCulture),difficulty,random,rewards);
        }

        if (!_mistGearTickets.IsEmpty
            && isBoss
            && definition.Id is 100003312u or 100003318u or (>= 100003380u and <= 100003434u)
            && random.Next(ProbabilityDenominator) < _settings.Rate("ticket"))
        {
            var ticket = _mistGearTickets[checked((int)random.Next((ulong)_mistGearTickets.Length))];
            rewards.Add(new LocalDungeonDropReward(0, ticket) { StackCount = 1, PvfDungeonReward = true });
        }

        return rewards.Count == 0 ? [] : rewards.ToImmutable();
    }

    /// <summary>天平柱子装备沿用 PVF 组 20300、4、3，档位、数量和材料读取 drop.etc。</summary>
    private ImmutableArray<LocalDungeonDropReward> RollArbitratorPillar(
        LocalDungeonState run,
        ushort actor,
        LocalDungeonMonster monster,
        LocalDungeonEquipmentGenerationParameters? generation,
        bool arbitratorBalancePity)
    {
        var customPool = !_arbitrator.CustomEpics.IsEmpty ? _arbitrator.CustomEpics : _customEpics;
        var weaponPool = !_arbitrator.WeaponEpics.IsEmpty
            ? _arbitrator.WeaponEpics
            : _arbitrator.CustomEpics.IsEmpty
                ? _fixedEpics
                : [];
        if (customPool.IsEmpty && weaponPool.IsEmpty && _dimMist is null)
            return [];

        var random = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, Hash);
        var initialDurability = generation is { DamagedEquipmentRatio: < 100 }
            ? new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, generation.BindInitialDurability(Hash))
            : null;
        var qualityRandom = generation is not null
            ? new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, generation.Hash)
            : null;

        var plan = LocalArbitratorGaugeRules.PlanPillarOutcome(run.Seed, arbitratorBalancePity, _settings.Pillar);
        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(12);

        // 1) 基础史诗（严格遵循 plan.BaseEpicCount：R=0 / SR=1 / SSR=1..2）
        for (int i = 0; i < plan.BaseEpicCount; i++)
        {
            bool forceCustom = i == 0 && (plan.BaseEpicCount >= 2 || plan.GuaranteedSsrBonus);
            bool pickCustom = !customPool.IsEmpty
                && (forceCustom || weaponPool.IsEmpty || random.Next(ProbabilityDenominator) < _settings.Rate("pillar_custom"));
            var pool = pickCustom ? customPool : weaponPool;
            if (pool.IsEmpty)
                continue;
            var template = pool[checked((int)random.Next((ulong)pool.Length))];
            rewards.Add(CreateEquipmentDrop(template, generation, initialDurability, qualityRandom, random));
        }

        int difficulty = Math.Clamp((int)run.Definition!.Difficulty,0,4);
        bool rolledHighValueBonus = _settings.Roll("pillar",difficulty,random,rewards,arbitratorBalancePity);

        // 3) PVF GROUP 4（领域之主105自定义传说）与 GROUP 3（深邃深渊之鳞100神器换装）
        if (!_arbitrator.Legends.IsEmpty && random.Next(ProbabilityDenominator) < _settings.Rate("pillar_legend"))
        {
            var legend = _arbitrator.Legends[checked((int)random.Next((ulong)_arbitrator.Legends.Length))];
            rewards.Add(CreateEquipmentDrop(legend, generation, initialDurability, qualityRandom, random));
        }
        if (!_arbitrator.Uniques.IsEmpty && random.Next(ProbabilityDenominator) < _settings.Rate("pillar_unique"))
        {
            var unique = _arbitrator.Uniques[checked((int)random.Next((ulong)_arbitrator.Uniques.Length))];
            rewards.Add(CreateEquipmentDrop(unique, generation, initialDurability, qualityRandom, random));
        }

        if (!_mistGearTickets.IsEmpty
            && random.Next(ProbabilityDenominator) < _settings.Rate("pillar_ticket", arbitratorBalancePity ? 1 : 0))
        {
            var ticket = _mistGearTickets[checked((int)random.Next((ulong)_mistGearTickets.Length))];
            AddMaterialReward(rewards, ticket, 1u);
            rolledHighValueBonus = true;
        }

        // 5) 普通局 SSR 彩光单黄保底：确保至少命中 1 份高价值大奖（锁1晶体/400雾核礼盒/白海传说卡册/小百变）
        if (plan.GuaranteedSsrBonus && !rolledHighValueBonus)
        {
            var ssrBonusPool = _settings.BonusPool(difficulty);
            if (!_mistGearTickets.IsEmpty)
                ssrBonusPool.Add(_mistGearTickets[checked((int)random.Next((ulong)_mistGearTickets.Length))]);
            if (ssrBonusPool.Count > 0)
                AddMaterialReward(rewards, ssrBonusPool[checked((int)random.Next((ulong)ssrBonusPool.Count))], 1u);
        }

        for(int n=0; arbitratorBalancePity && n<_settings.Rate("pillar_pity_count"); n++)
        {
            var pityPool = !customPool.IsEmpty ? customPool : weaponPool;
            if (!pityPool.IsEmpty)
            {
                var pityTemplate = pityPool[checked((int)random.Next((ulong)pityPool.Length))];
                rewards.Add(CreateEquipmentDrop(pityTemplate, generation, initialDurability, qualityRandom, random));
            }
        }

        return rewards.Count == 0 ? [] : rewards.ToImmutable();
    }

    private static LocalDungeonDropReward CreateEquipmentDrop(
        LocalItemTemplate template,
        LocalDungeonEquipmentGenerationParameters? generation,
        LocalDungeonDropCatalog.StableDraw? initialDurability,
        LocalDungeonDropCatalog.StableDraw? qualityRandom,
        LocalDungeonDropCatalog.StableDraw random)
    {
        ushort durability = template.MaximumDurability;
        if (initialDurability is not null && durability > 0)
            durability = generation!.RollInitialDurability(durability, initialDurability.Next);
        uint quality = qualityRandom is not null
            ? generation!.RollQuality(0, qualityRandom.Next)
            : checked((uint)random.Next(999_999_998) + 1);
        return new LocalDungeonDropReward(0, template, quality, durability);
    }

    private ImmutableArray<LocalDungeonDropReward> RollStormCastle(
        LocalDungeonState run,
        ushort actor,
        LocalDungeonMonster monster,
        LocalDungeonDefinition definition)
    {
        var random = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, Hash);
        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(8);
        bool isBoss = monster.Type == 3;
        bool isAdventure = definition.Id == 400002193u;

        _settings.Roll(isBoss ? definition.Id.ToString(CultureInfo.InvariantCulture) : "castle_trash",
            Math.Clamp((int)definition.Difficulty,0,4), random, rewards);
        if (isAdventure && isBoss)
        {
            if (!_storm.StormCastleRareArtifacts.IsDefaultOrEmpty
                && random.Next(ProbabilityDenominator) < _settings.Rate("rare"))
            {
                var artifact = _storm.StormCastleRareArtifacts[checked((int)random.Next((ulong)_storm.StormCastleRareArtifacts.Length))];
                rewards.Add(new LocalDungeonDropReward(0, null, checked((uint)random.Next(999_999_998) + 1), artifact.MaximumDurability)
                {
                    Artifact = artifact
                });
            }
            if (!_storm.StormCastleUniqueArtifacts.IsDefaultOrEmpty
                && random.Next(ProbabilityDenominator) < _settings.Rate("unique"))
            {
                var artifact = _storm.StormCastleUniqueArtifacts[checked((int)random.Next((ulong)_storm.StormCastleUniqueArtifacts.Length))];
                rewards.Add(new LocalDungeonDropReward(0, null, checked((uint)random.Next(999_999_998) + 1), artifact.MaximumDurability)
                {
                    Artifact = artifact
                });
            }
        }

        return rewards.Count == 0 ? [] : rewards.ToImmutable();
    }

    private static void AddMaterialReward(
        ImmutableArray<LocalDungeonDropReward>.Builder rewards,
        LocalItemTemplate template,
        uint count)
        => rewards.Add(new LocalDungeonDropReward(0, template) { StackCount = Math.Min(count, template.StackLimit), PvfDungeonReward = true });

    private static LocalItemTemplate? ResolveSupportedMaterial(LocalItemTemplate? template)
        => template is { Kind: LocalItemKind.Stackable }
            && LocalItemRules.ValidTemplate(template)
            && !template.CashPackage && !template.CashPackageReward && !template.FateCollection
            ? template
            : null;

    private static bool EligibleDungeon(LocalDungeonDefinition definition)
        // 旧主线也配置了难度掉落组。这里只追加满级专属产物，原生掉落由各自目录处理。
        => definition.MinimumLevel >= 110
            ? definition.HasClient110DropGroups || definition.AllowsOrdinaryMonsterDrops
            : definition.HasClient110DropGroups && LocalDungeonCatalog.Client110EndgameDungeonIds.Contains(definition.Id);

    private LocalItemTemplate? PickTemplate(
        LocalDungeonDropCatalog.StableDraw random,
        int difficulty,
        ImmutableArray<LocalItemTemplate> dungeonPool)
    {
        if (!dungeonPool.IsEmpty && random.Next(ProbabilityDenominator) < _settings.Rate("specific"))
            return dungeonPool[checked((int)random.Next((ulong)dungeonPool.Length))];

        bool pickCustom = !_customEpics.IsEmpty && (_fixedEpics.IsEmpty || random.Next(ProbabilityDenominator) < _settings.Rate("custom",difficulty));
        var pool = pickCustom ? _customEpics : _fixedEpics;
        return pool.IsEmpty ? null : pool[checked((int)random.Next((ulong)pool.Length))];
    }

    private static bool IsSupportedEpic(LocalItemTemplate template)
        => LocalItemRules.ValidTemplate(template)
            && template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
            && !LocalDungeonDropRules.HasLifetime(template)
            && !template.AccountCommonInventory
            && !template.InitialSealed
            && template.MythologyHash is null;

    private static bool IsSupportedArbitratorBonusEquipment(LocalItemTemplate template)
        => LocalItemRules.ValidTemplate(template)
            && template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
            && !LocalDungeonDropRules.HasLifetime(template)
            && !template.AccountCommonInventory
            && template.MythologyHash is null;

    private static ImmutableArray<LocalItemTemplate> ResolveValidTemplates(ImmutableArray<uint> ids, LocalPvfItemTemplates items)
    {
        var builder = ImmutableArray.CreateBuilder<LocalItemTemplate>();
        foreach (uint id in ids)
        {
            if (items.Get(id) is { } template && IsSupportedEpic(template))
                builder.Add(template);
        }
        return builder.ToImmutable();
    }

    private static ImmutableArray<LocalItemTemplate> ResolveValidArbitratorBonusEquipment(ImmutableArray<uint> ids, LocalPvfItemTemplates items)
    {
        var builder = ImmutableArray.CreateBuilder<LocalItemTemplate>();
        foreach (uint id in ids)
        {
            if (items.Get(id) is { } template && IsSupportedArbitratorBonusEquipment(template))
                builder.Add(template);
        }
        return builder.ToImmutable();
    }

    private static ImmutableArray<LocalItemTemplate> NormalizeEquipmentTemplates(
        ImmutableArray<LocalItemTemplate> templates,
        Func<LocalItemTemplate, bool> predicate)
        => templates.IsDefaultOrEmpty
            ? []
            : templates
                .Where(predicate)
                .DistinctBy(t => t.TemplateId)
                .OrderBy(t => t.TemplateId)
                .ToImmutableArray();

    private static LocalClient110EpicDropCatalog Create(
        ImmutableArray<LocalItemTemplate> fixedEpics,
        ImmutableArray<LocalItemTemplate> customEpics,
        ImmutableDictionary<uint, ImmutableArray<LocalItemTemplate>> dungeonEpics,
        LocalItemTemplate? darkEyeBattery,
        LocalItemTemplate? efficientDarkEyeBattery,
        LocalItemTemplate? dimMist,
        LocalItemTemplate? refinedMist,
        LocalItemTemplate? mistCore,
        ImmutableArray<LocalItemTemplate> mistGearTickets,
        StormDropTemplates storm,
        ArbitratorDropTemplates arbitrator, DropSettings settings)
    {
        var rareArtifacts = storm.StormCastleRareArtifacts.IsDefault ? ImmutableArray<LocalSpecialTemplate>.Empty : storm.StormCastleRareArtifacts;
        var uniqueArtifacts = storm.StormCastleUniqueArtifacts.IsDefault ? ImmutableArray<LocalSpecialTemplate>.Empty : storm.StormCastleUniqueArtifacts;
        var normalizedStorm = storm with
        {
            StormCastleRareArtifacts = rareArtifacts,
            StormCastleUniqueArtifacts = uniqueArtifacts
        };
        var arbCustom = arbitrator.CustomEpics.IsDefault ? ImmutableArray<LocalItemTemplate>.Empty : arbitrator.CustomEpics;
        var arbWeapon = arbitrator.WeaponEpics.IsDefault ? ImmutableArray<LocalItemTemplate>.Empty : arbitrator.WeaponEpics;
        var arbLegend = arbitrator.Legends.IsDefault ? ImmutableArray<LocalItemTemplate>.Empty : arbitrator.Legends;
        var arbUnique = arbitrator.Uniques.IsDefault ? ImmutableArray<LocalItemTemplate>.Empty : arbitrator.Uniques;
        var normalizedArbitrator = arbitrator with
        {
            CustomEpics = arbCustom,
            WeaponEpics = arbWeapon,
            Legends = arbLegend,
            Uniques = arbUnique
        };
        string identity = Policy + "\nrules:" + settings.Source
            + "\nfixed:" + string.Join(',', fixedEpics.Select(t => t.TemplateId))
            + "\ncustom:" + string.Join(',', customEpics.Select(t => t.TemplateId))
            + "\ndungeons:" + string.Join(';', dungeonEpics.OrderBy(p => p.Key)
                .Select(p => $"{p.Key}:{string.Join(',', p.Value.Select(t => t.TemplateId))}"))
            + "\nbattery:" + (darkEyeBattery?.TemplateId ?? 0) + "," + (efficientDarkEyeBattery?.TemplateId ?? 0)
            + "\nseon:" + (dimMist?.TemplateId ?? 0) + "," + (refinedMist?.TemplateId ?? 0) + "," + (mistCore?.TemplateId ?? 0)
            + "\nmist:" + mistGearTickets.Length
            + "\nstorm:" + string.Join(',', new uint[]
            {
                normalizedStorm.DimensionalStormFragment?.TemplateId ?? 0,
                normalizedStorm.Beryl?.TemplateId ?? 0,
                normalizedStorm.HarmoniousCrystal?.TemplateId ?? 0,
                normalizedStorm.GoldenBeryl?.TemplateId ?? 0,
                normalizedStorm.UntradableGoldenBeryl?.TemplateId ?? 0,
                normalizedStorm.CondensedBeryl?.TemplateId ?? 0,
                normalizedStorm.ShiningHarmoniousCrystal?.TemplateId ?? 0,
                normalizedStorm.CondensedMistCore?.TemplateId ?? 0,
                normalizedStorm.FlawlessMistCore?.TemplateId ?? 0
            })
            + "\nstormRare:" + string.Join(',', rareArtifacts.Select(t => t.TemplateId))
            + "\nstormUnique:" + string.Join(',', uniqueArtifacts.Select(t => t.TemplateId))
            + "\narbMat:" + string.Join(',', new uint[]
            {
                normalizedArbitrator.WarpedDimensionCube?.TemplateId ?? 0,
                normalizedArbitrator.MutatedDimensionCube?.TemplateId ?? 0,
                normalizedArbitrator.ClearMistCrystal1Lock?.TemplateId ?? 0,
                normalizedArbitrator.MistCoreBox400?.TemplateId ?? 0,
                normalizedArbitrator.WhiteSeaLegendCardBook?.TemplateId ?? 0
            })
            + "\narbCustom:" + string.Join(',', arbCustom.Select(t => t.TemplateId))
            + "\narbWeapon:" + string.Join(',', arbWeapon.Select(t => t.TemplateId))
            + "\narbLegend:" + string.Join(',', arbLegend.Select(t => t.TemplateId))
            + "\narbUnique:" + string.Join(',', arbUnique.Select(t => t.TemplateId));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return new(hash, fixedEpics, customEpics, dungeonEpics,
            darkEyeBattery, efficientDarkEyeBattery, dimMist, refinedMist, mistCore, mistGearTickets, normalizedStorm, normalizedArbitrator, settings);
    }

    private static CachedPool ScanPvfPool(PvfResourceProvider resources, CancellationToken cancellationToken)
    {
        var eqEntries = resources.ReadCommerceIndex("equipment").Entries
            .Where(pair => pair.Key >= 100_000_000)
            .OrderBy(pair => pair.Key)
            .ToArray();

        int maxBytes = resources.BudgetPolicy.IsClient110 ? Math.Min(resources.BudgetPolicy.MaxScriptBytes, 128 * 1024) : 65536;
        var fixedIds = ImmutableArray.CreateBuilder<uint>();
        var customIds = ImmutableArray.CreateBuilder<uint>();

        ResourcePreparationBatch.Run(eqEntries, entry =>
        {
            try
            {
                string text = resources.ReadText(entry.Value, maxBytes);
                if (!TryClassify105Epic(text, out bool isCustom))
                    return ((uint Id, bool IsCustom)?)null;
                return ((uint)entry.Key, isCustom);
            }
            catch (InvalidDataException) { return null; }
            catch (FileNotFoundException) { return null; }
        }, row =>
        {
            if (row is not { } item) return;
            if (item.IsCustom) customIds.Add(item.Id);
            else fixedIds.Add(item.Id);
        }, cancellationToken, concurrency: Math.Clamp(Environment.ProcessorCount, 1, 8));

        var fixedSet = fixedIds.ToHashSet();
        var customSet = customIds.ToHashSet();
        var allEligible = fixedSet.Concat(customSet).ToHashSet();
        var dungeonMap = ParseCustomRoutingWay(resources, allEligible);
        var groups = ParseDungeonDropGroups(resources, allEligible, fixedSet, customSet);

        if (!groups.StormWrathGrowthEpics.IsEmpty)
        {
            var merged = dungeonMap.ToBuilder();
            uint[] stormWrathIds = [100003221u, 100003220u, 100003294u, 100003295u, 100003296u, 100003297u];
            foreach (uint dungeonId in stormWrathIds)
            {
                merged[dungeonId] = merged.TryGetValue(dungeonId, out var existing)
                    ? existing.Concat(groups.StormWrathGrowthEpics).Distinct().Order().ToImmutableArray()
                    : groups.StormWrathGrowthEpics;
            }
            dungeonMap = merged.ToImmutable();
        }

        return new CachedPool(
            fixedIds.Order().ToImmutableArray(),
            customIds.Order().ToImmutableArray(),
            dungeonMap,
            groups.RareArtifacts,
            groups.UniqueArtifacts,
            groups.ArbitratorCustomEpics,
            groups.ArbitratorWeaponEpics,
            groups.ArbitratorLegends,
            groups.ArbitratorUniques);
    }

    private sealed record ParsedDungeonDropGroups(
        ImmutableArray<uint> RareArtifacts,
        ImmutableArray<uint> UniqueArtifacts,
        ImmutableArray<uint> StormWrathGrowthEpics,
        ImmutableArray<uint> ArbitratorCustomEpics,
        ImmutableArray<uint> ArbitratorWeaponEpics,
        ImmutableArray<uint> ArbitratorLegends,
        ImmutableArray<uint> ArbitratorUniques);

    private static ParsedDungeonDropGroups ParseDungeonDropGroups(
        PvfResourceProvider resources,
        HashSet<uint> eligibleEpics,
        HashSet<uint> fixedEpics,
        HashSet<uint> customEpics)
    {
        string text;
        try
        {
            text = resources.ReadText("etc/dungeondroptablebygroup.etc", resources.BudgetPolicy.MaxScriptBytes);
        }
        catch (FileNotFoundException) { return new([], [], [], [], [], [], []); }
        catch (InvalidDataException) { return new([], [], [], [], [], [], []); }

        static ImmutableArray<uint> ExtractGroupIds(string source, int groupId)
        {
            var match = Regex.Match(source, $@"(?ms)\[group\]\s*{groupId}\b[\s\S]*?\[/table\]", RegexOptions.CultureInvariant);
            if (!match.Success)
                return [];
            return Regex.Matches(match.Value, @"\b(\d{8,10})\b", RegexOptions.CultureInvariant)
                .Select(m => uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ? id : 0u)
                .Where(id => id != 0u)
                .Distinct()
                .Order()
                .ToImmutableArray();
        }

        var rare = ExtractGroupIds(text, StormCastleRareArtifactGroupId);
        var unique = ExtractGroupIds(text, StormCastleUniqueArtifactGroupId);
        var growthEpics = ExtractGroupIds(text, StormWrathGrowthEpicGroupId)
            .Where(eligibleEpics.Contains)
            .ToImmutableArray();
        var arbEpics = ExtractGroupIds(text, ArbitratorEpicGroupId);
        var arbCustom = arbEpics.Where(customEpics.Contains).ToImmutableArray();
        var arbWeapon = arbEpics.Where(fixedEpics.Contains).ToImmutableArray();
        var arbLegends = ExtractGroupIds(text, ArbitratorLegendGroupId);
        var arbUniques = ExtractGroupIds(text, ArbitratorUniqueGroupId);
        return new(rare, unique, growthEpics, arbCustom, arbWeapon, arbLegends, arbUniques);
    }

    private static ImmutableArray<LocalSpecialTemplate> LoadPetArtifactTemplates(
        PvfResourceProvider resources,
        ImmutableArray<uint> ids)
    {
        if (ids.IsDefaultOrEmpty)
            return [];
        var eqIndex = resources.ReadCommerceIndex("equipment").Entries;
        int maxBytes = resources.BudgetPolicy.IsClient110 ? Math.Min(resources.BudgetPolicy.MaxScriptBytes, 128 * 1024) : 65536;
        var builder = ImmutableArray.CreateBuilder<LocalSpecialTemplate>(ids.Length);
        foreach (uint id in ids.Distinct().Order())
        {
            if (!eqIndex.TryGetValue(id, out var path))
                continue;
            try
            {
                string script = resources.ReadText(path, maxBytes);
                string hash = resources.Probe(path).Sha256;
                var template = LocalPvfSpecialTemplates.ParseGift(id, script, hash, out _);
                if (template.Kind == LocalSpecialItemKind.PetArtifact
                    && LocalSpecialAssetsRules.ValidTemplate(template)
                    && template.ResourceExpiration is null
                    && template.RelativeLifetimeSeconds == 0
                    && !template.DailyDeletion
                    && template.WeeklyDeletionDay is null)
                {
                    builder.Add(template);
                }
            }
            catch (InvalidDataException) { }
            catch (FileNotFoundException) { }
        }
        return builder.ToImmutable();
    }

    private static ImmutableArray<LocalSpecialTemplate> NormalizePetArtifacts(ImmutableArray<LocalSpecialTemplate> templates)
        => templates.IsDefaultOrEmpty
            ? []
            : templates
                .Where(t => t.Kind == LocalSpecialItemKind.PetArtifact && LocalSpecialAssetsRules.ValidTemplate(t))
                .DistinctBy(t => t.TemplateId)
                .OrderBy(t => t.TemplateId)
                .ToImmutableArray();

    internal static bool TryClassify105Epic(string script, out bool isCustom)
    {
        isCustom = false;
        if (string.IsNullOrWhiteSpace(script)) return false;

        var lvMatch = Regex.Match(script, @"\[minimum level\]\s*(\d+)", RegexOptions.CultureInvariant);
        if (!lvMatch.Success || !int.TryParse(lvMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minLevel) || minLevel != 105)
            return false;

        var rarMatch = Regex.Match(script, @"\[rarity\]\s*(\d+)", RegexOptions.CultureInvariant);
        if (!rarMatch.Success || rarMatch.Groups[1].Value != "4")
            return false;

        if (script.Contains("[disable random drop]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[fusion option]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[option fusion]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[part set index]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[expiration date]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[usable period]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("成长的冒险家装备", StringComparison.Ordinal)
            || PlaceholderExplainRegex.IsMatch(script))
            return false;

        var nameMatch = Regex.Match(script, @"\[name\]\s*`([^`]*)`", RegexOptions.CultureInvariant);
        if (!nameMatch.Success) return false;
        string name = nameMatch.Groups[1].Value.Trim();
        if (name.Length == 0
            || name.StartsWith("神 :", StringComparison.Ordinal)
            || name.StartsWith("神:", StringComparison.Ordinal)
            || PlaceholderNameRegex.IsMatch(name)
            || name.Contains("兑换券", StringComparison.Ordinal)
            || name.Contains("测试", StringComparison.Ordinal)
            || name.Contains("dummy", StringComparison.OrdinalIgnoreCase)
            || name.Contains("(期限)", StringComparison.Ordinal)
            || name.Contains("（期限）", StringComparison.Ordinal)
            || name.Contains("未定义", StringComparison.Ordinal)
            || name.Contains("不可用", StringComparison.Ordinal))
            return false;
        foreach (string prefix in FusionNamePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return false;
        }
        foreach (string prefix in ExcludedNonDropPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return false;
        }

        foreach (string prefix in CustomEpicPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                isCustom = true;
                return true;
            }
        }
        return true;
    }

    private static ImmutableDictionary<uint, ImmutableArray<uint>> ParseCustomRoutingWay(
        PvfResourceProvider resources,
        HashSet<uint> eligibleEpics)
    {
        if (eligibleEpics.Count == 0)
            return ImmutableDictionary<uint, ImmutableArray<uint>>.Empty;

        string text;
        try
        {
            text = resources.ReadText("etc/itemdictionary/customroutingway.etc", resources.BudgetPolicy.MaxScriptBytes);
        }
        catch (FileNotFoundException) { return ImmutableDictionary<uint, ImmutableArray<uint>>.Empty; }
        catch (InvalidDataException) { return ImmutableDictionary<uint, ImmutableArray<uint>>.Empty; }

        var buckets = new Dictionary<uint, HashSet<uint>>();
        foreach (Match match in Regex.Matches(
            text,
            @"`item`\s+(?<item>\d+)\s+`[^`]+`\s+`\{dungeon index\}`\s+(?<dgn>\d+)",
            RegexOptions.CultureInvariant))
        {
            if (!uint.TryParse(match.Groups["item"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint itemId)
                || !uint.TryParse(match.Groups["dgn"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint dungeonId)
                || !eligibleEpics.Contains(itemId))
                continue;

            if (!buckets.TryGetValue(dungeonId, out var set))
                buckets[dungeonId] = set = [];
            set.Add(itemId);
        }

        var builder = ImmutableDictionary.CreateBuilder<uint, ImmutableArray<uint>>();
        foreach (var pair in buckets.OrderBy(p => p.Key))
            builder[pair.Key] = pair.Value.Order().ToImmutableArray();
        return builder.ToImmutable();
    }
}
