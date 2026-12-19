using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN 神界「装备特性 / 天赋书」（C2137 / ACK2137 / N2432 + N2 Mode1/Mode3 36B 头部 + 名望联动）端到端回归测试。
/// </summary>
public static class Client110EquipmentSpecificityTests
{
    private static readonly string HashA = new('A', 64);
    private static readonly string HashB = new('B', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN equipment specificity PVF parsing, Seon110/inviolability level formula & fame tier bonus",
            PvfParsingFormulaAndFameBonusFlow);
        yield return ("110CN equipment specificity C2137 39B trim/codec, N2432 30B packed layout & N2 Mode1/Mode3 36B aligned header",
            CodecTrimN2432AndMode1Mode3AlignmentFlow);
        yield return ("110CN equipment specificity C2137 host flow: save, point/node/dungeon rejection, reset & JSON persistence",
            C2137SaveRejectResetAndPersistenceFlow);
        yield return ("110CN equipment specificity auto-syncs N2432 on worn C2134 Seon upgrade and worn C2012 option growth",
            WornSeonUpgradeAndGrowthAutoSyncN2432Flow);
    }

    private static Task PvfParsingFormulaAndFameBonusFlow()
    {
        const string specEtc = """
            [required option level]
            1 1 2 120 3 240 4 360 5 480
            [required option level]

            [group]
            1
            [name]
            `异常状态`
            [Specificityindex]
            1
            [list]
            1 2 3 4
            [/list]
            [/Specificityindex]
            [Specificityindex]
            2
            [list]
            13 14
            [/list]
            [/Specificityindex]
            [Specificityindex]
            3
            [list]
            5 6 7 8
            [/list]
            [/Specificityindex]
            [Specificityindex]
            4
            [list]
            17 18
            [/list]
            [/Specificityindex]
            [Specificityindex]
            5
            [list]
            9 10 11 12
            [/list]
            [/Specificityindex]
            [/group]

            [inviolability bonus]
            60 0 61 4 70 40 80 80
            [/inviolability bonus]
            """;

        var table = Client110GrowthCatalog.ParseEquipmentSpecificityTable(specEtc);
        Check.Equal(5, table.RequiredOptionLevels.Length);
        Check.Equal(1, table.RequiredOptionLevels[0]);
        Check.Equal(480, table.RequiredOptionLevels[4]);
        Check.True(table.TierNodesByCategory[1][1].Contains(13u));
        Check.True(table.TierNodesByCategory[1][1].Contains(14u));
        Check.Equal(80, table.LookupInviolabilityBonus(80));
        Check.Equal(0, table.LookupInviolabilityBonus(60));

        // 门槛边界验证（DNF.exe 0x49c380）
        Check.Equal((byte)0, LocalEquipmentSpecificityRules.ComputeUnlockedPoints(0, table));
        Check.Equal((byte)1, LocalEquipmentSpecificityRules.ComputeUnlockedPoints(1, table));
        Check.Equal((byte)1, LocalEquipmentSpecificityRules.ComputeUnlockedPoints(119, table));
        Check.Equal((byte)2, LocalEquipmentSpecificityRules.ComputeUnlockedPoints(120, table));
        Check.Equal((byte)3, LocalEquipmentSpecificityRules.ComputeUnlockedPoints(240, table));
        Check.Equal((byte)4, LocalEquipmentSpecificityRules.ComputeUnlockedPoints(360, table));
        Check.Equal((byte)5, LocalEquipmentSpecificityRules.ComputeUnlockedPoints(480, table));

        // 105 满 80 未升神 -> 0；110 仙 40 -> +40；领域之主 80 级 -> +80
        var catalog = new SpecificityTestCatalog(table);
        ulong max105Exp = catalog.ExpForLevel(80, isSeon110: false);
        ulong seon40Exp = catalog.ExpForLevel(40, isSeon110: true);
        var worn = new LocalItemAsset[]
        {
            MakeEquipment(3, 14, 100051112u, 14, 105, max105Exp), // 普通 105 满 80: 0
            MakeEquipment(3, 15, 100151112u, 15, 110, seon40Exp), // 110 仙 40: +40
            MakeEquipment(3, 16, 100109999u, 16, 105, max105Exp)  // 不可侵犯 80: +80
        };
        uint totalLv = LocalEquipmentSpecificityRules.ComputeTotalOptionLevel(worn, catalog);
        Check.Equal(120u, totalLv);
        Check.Equal((byte)2, LocalEquipmentSpecificityRules.ComputeUnlockedPoints(totalLv, table));

        // 名望表 [equipment specificity fame value] 120 60 60 60 60 联动
        const string fameEtc = """
            [equipment specificity fame value]
            120 60 60 60 60
            [/equipment specificity fame value]
            """;
        var fameCatalog = Client110FameCatalog.FromScriptText(fameEtc, catalog);
        Check.Equal(0, fameCatalog.LookupEquipmentSpecificityFame(0));
        Check.Equal(120, fameCatalog.LookupEquipmentSpecificityFame(1));
        Check.Equal(180, fameCatalog.LookupEquipmentSpecificityFame(2));
        Check.Equal(240, fameCatalog.LookupEquipmentSpecificityFame(3));
        Check.Equal(300, fameCatalog.LookupEquipmentSpecificityFame(4));
        Check.Equal(360, fameCatalog.LookupEquipmentSpecificityFame(5));

        var (acc, assets) = BuildTownSessionState(Guid.NewGuid(), worn);
        uint baseFame = fameCatalog.ComputeFame(acc, acc.Selected!, assets);

        // 点亮 2 层（当前解锁 2 点） -> +180 名望
        var charWith2 = acc.Selected! with
        {
            Gameplay = LocalEquipmentSpecificityRules.WithSelection(
                acc.Selected!.Gameplay, new LocalEquipmentSpecificitySelection(1, 1, 13, 0, 0, 0))
        };
        Check.Equal(baseFame + 180u, fameCatalog.ComputeFame(acc, charWith2, assets));

        // 已保存 4 层但当前装备仅解锁 2 点 -> 仅按 ActiveTierCount=2 计 +180 名望
        var charWith4SavedBut2Unlocked = acc.Selected! with
        {
            Gameplay = LocalEquipmentSpecificityRules.WithSelection(
                acc.Selected!.Gameplay, new LocalEquipmentSpecificitySelection(1, 1, 13, 5, 17, 0))
        };
        Check.Equal(baseFame + 180u, fameCatalog.ComputeFame(acc, charWith4SavedBut2Unlocked, assets));
        return Task.CompletedTask;
    }

    private static Task CodecTrimN2432AndMode1Mode3AlignmentFlow()
    {
        // 1) C2137: 39B 逻辑体 + 9B 零填充 = 48B (16B 块对齐) -> Trim 后 39B
        byte[] padded48 = new byte[48];
        padded48[0] = 0xAA;
        padded48[12] = 0x55;
        padded48[13] = 3; // category = 3 (功能)
        padded48[14] = 3; // selectedCount = 3
        BinaryPrimitives.WriteUInt32LittleEndian(padded48.AsSpan(15, 4), 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(padded48.AsSpan(19, 4), 14u);
        BinaryPrimitives.WriteUInt32LittleEndian(padded48.AsSpan(23, 4), 7u);

        byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, Client110GrowthPackets.EquipmentSpecificitySaveOpcode, padded48);
        Check.Equal(39, trimmed.Length);
        var req = Client110GrowthPackets.ReadEquipmentSpecificitySave110(trimmed);
        Check.Equal((byte)3, req.Category);
        Check.Equal((byte)3, req.SelectedCount);
        Check.Equal(2u, req.Slot0);
        Check.Equal(14u, req.Slot1);
        Check.Equal(7u, req.Slot2);
        Check.Equal(0u, req.Slot3);
        Check.Equal(0u, req.Slot4);
        Check.Equal(0u, req.Slot5);

        // 2) N2432: 34.3.5.6 固定 207B 新布局
        var specView = new LocalEquipmentSpecificityView(480u, 6, 5, 1, 13, 5, 17, 9, 0);
        byte[] n2432 = Client110GrowthPackets.EquipmentSpecificityNotice(specView);
        Check.Equal(207, n2432.Length);
        Check.Equal(480u, BinaryPrimitives.ReadUInt32LittleEndian(n2432.AsSpan(0, 4)));
        Check.Equal((byte)6, n2432[4]);
        Check.Equal((byte)5, n2432[5]);
        Check.True(n2432.AsSpan(6).IndexOfAnyExcept((byte)0) < 0);

        // 3) N2 Mode1 (header starts at offset 5, 61B, spec at +0x19..+0x3c) & Mode3 (header starts at offset 5, 67B, spec at +0x1f..+0x42)
        var view = new LocalCharacterView(
            Id: 101,
            Name: "SpecHero",
            Job: 0,
            Level: 110,
            GrowType: 1,
            Created: 1,
            Stats: new byte[LocalEntryPackets.StatsBytes],
            TutorialDone: true)
        {
            Fame = 55123u,
            AdventureLevel = 42u,
            ServerGroup = 1,
            Channel = 1,
            EquipmentSpecificity = specView
        };

        byte[] mode1 = Client110EntryPackets.Mode1(view);
        ReadOnlySpan<byte> m1Hdr = mode1.AsSpan(5, Client110EntryPackets.Mode1HeaderBytes);
        Check.Equal(55123u, BinaryPrimitives.ReadUInt32LittleEndian(m1Hdr.Slice(Client110EntryPackets.Mode1FameOffset, 4)));
        AssertAlignedSpec36(m1Hdr.Slice(Client110EntryPackets.Mode1EquipmentSpecificityOffset, 36), specView);

        byte[] mode3 = Client110EntryPackets.Mode3(view);
        ReadOnlySpan<byte> m3Hdr = mode3.AsSpan(5, Client110EntryPackets.Mode3HeaderBytes);
        Check.Equal(42u, BinaryPrimitives.ReadUInt32LittleEndian(m3Hdr.Slice(Client110EntryPackets.Mode3AdventureLevelOffset, 4)));
        Check.Equal(55123u, BinaryPrimitives.ReadUInt32LittleEndian(m3Hdr.Slice(Client110EntryPackets.Mode3FameOffset, 4)));
        AssertAlignedSpec36(m3Hdr.Slice(Client110EntryPackets.Mode3EquipmentSpecificityOffset, 36), specView);
        return Task.CompletedTask;
    }

    private static async Task C2137SaveRejectResetAndPersistenceFlow()
    {
        var catalog = new SpecificityTestCatalog(Client110EquipmentSpecificityTable.Default);
        var fameCatalog = Client110FameCatalog.FromScriptText(
            "[equipment specificity fame value]\n120 60 60 60 60\n[/equipment specificity fame value]", catalog);

        var prevFameResolver = LocalActorProjection.Client110FameResolver;
        var prevGrowthResolver = LocalActorProjection.Client110GrowthCatalogResolver;
        LocalActorProjection.Client110FameResolver = (acc, ch, ast) => fameCatalog.ComputeFame(acc, ch, ast);
        LocalActorProjection.Client110GrowthCatalogResolver = () => catalog;
        try
        {
            ulong seon40Exp = catalog.ExpForLevel(40, isSeon110: true);
            // 穿戴 6 件仙 40 装备 => totalOptionLevel = 240 => 解锁 3 点
            var worn = new[]
            {
                MakeEquipment(3, 14, 100051112u, 14, 110, seon40Exp),
                MakeEquipment(3, 15, 100151112u, 15, 110, seon40Exp),
                MakeEquipment(3, 16, 100101112u, 16, 110, seon40Exp),
                MakeEquipment(3, 17, 100251112u, 17, 110, seon40Exp),
                MakeEquipment(3, 18, 100201112u, 18, 110, seon40Exp),
                MakeEquipment(3, 19, 100301112u, 19, 110, seon40Exp),
            };

            var store = new InMemorySpecificityStore();
            ICommandExecutor chain = new LocalClient110GrowthExecutor(store, catalog, new SeedInnerExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 42);
            await using var session = new GameSession(88, chain);
            var (account, assets) = BuildTownSessionState(session.Id, worn);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedCommand(account, assets), CancellationToken.None);

            var handlers = Client110GrowthModule.BuildCommandHandlers();
            var handler = handlers[Client110GrowthPackets.EquipmentSpecificitySaveOpcode];
            uint baseFame = fameCatalog.ComputeFame(account, account.Selected!, assets);

            // 1) 合法保存 3 层（分支 1: [1, 13, 5, 0, 0, 0]）
            var sent1 = new List<WirePacket>();
            var res1 = await handler.HandleAsync(BuildC2137Packet(1, 1, 3, 1, 13, 5, 0, 0, 0), MakeContext(session, sent1), CancellationToken.None);
            Check.Equal("Client110EquipmentSpecificitySucceeded", res1.Outcome);

            var n2432 = sent1.Single(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.EquipmentSpecificityNoticeOpcode);
            Check.Equal(207, n2432.Body.Length);
            Check.Equal(240u, BinaryPrimitives.ReadUInt32LittleEndian(n2432.Body.AsSpan(0, 4)));
            Check.Equal((byte)1, n2432.Body[4]);
            Check.Equal((byte)3, n2432.Body[5]);
            Check.True(n2432.Body.AsSpan(6).IndexOfAnyExcept((byte)0) < 0);

            var n2265 = sent1.Single(p => p.Class == 0 && p.Opcode == Client110EntryPackets.FameUpdateNoticeOpcode);
            Check.Equal(baseFame + 240u, BinaryPrimitives.ReadUInt32LittleEndian(n2265.Body.AsSpan(4, 4)));

            var ack1 = sent1.Single(p => p.Class == 1 && p.Opcode == Client110GrowthPackets.EquipmentSpecificitySaveOpcode);
            Check.Bytes([1], ack1.Body);

            // 验证 JSON 持久化可完整 round-trip
            var persistedChar = session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            string json = JsonSerializer.Serialize(persistedChar.Gameplay);
            var roundTripped = JsonSerializer.Deserialize<LocalGameplayProfile>(json)!;
            Check.Equal((byte)1, roundTripped.EquipmentSpecificity!.Category);
            Check.Equal(13u, roundTripped.EquipmentSpecificity.Slot1);
            Check.Equal(5u, roundTripped.EquipmentSpecificity.Slot2);

            // 2) 超点拒绝（请求 4 点 > 解锁 3 点）
            var sent2 = new List<WirePacket>();
            var res2 = await handler.HandleAsync(BuildC2137Packet(2, 1, 4, 1, 13, 5, 17, 0, 0), MakeContext(session, sent2), CancellationToken.None);
            Check.Equal("Client110EquipmentSpecificityRejected", res2.Outcome);
            var ack2 = sent2.Single(p => p.Class == 1 && p.Opcode == Client110GrowthPackets.EquipmentSpecificitySaveOpcode);
            Check.Equal(3, ack2.Body.Length);
            Check.Equal((byte)0, ack2.Body[0]);

            // 3) 非法节点拒绝（第 2 层节点只能是 13/14，传 5 应拒）
            var sent3 = new List<WirePacket>();
            var res3 = await handler.HandleAsync(BuildC2137Packet(3, 1, 2, 1, 5, 0, 0, 0, 0), MakeContext(session, sent3), CancellationToken.None);
            Check.Equal("Client110EquipmentSpecificityRejected", res3.Outcome);

            // 4) 副本战斗中禁止修改天赋（返回 error=1）
            var curAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
            var curAssets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var activeDungeon = new LocalDungeonState(
                curAccount.OwnerGuid, curAccount.Epoch, curAccount.Selected!.Id,
                LocalDungeonPhase.Ready, 1, []);
            await session.SubmitAsync(new SeedCommand(curAccount, curAssets, activeDungeon), CancellationToken.None);

            var sent4 = new List<WirePacket>();
            var res4 = await handler.HandleAsync(BuildC2137Packet(4, 1, 1, 1, 0, 0, 0, 0, 0), MakeContext(session, sent4), CancellationToken.None);
            Check.Equal("Client110EquipmentSpecificityRejected", res4.Outcome);
            var ack4 = sent4.Single(p => p.Class == 1 && p.Opcode == Client110GrowthPackets.EquipmentSpecificitySaveOpcode);
            Check.Bytes([0, 1, 0], ack4.Body);

            // 5) 离开副本后全 0 重置（携带当前页签 category=1, selectedCount=0）应归范为 Empty 并回落名望
            await session.SubmitAsync(new SeedCommand(curAccount, curAssets, LocalDungeonState.Empty), CancellationToken.None);
            var sent5 = new List<WirePacket>();
            var res5 = await handler.HandleAsync(BuildC2137Packet(5, 1, 0, 0, 0, 0, 0, 0, 0), MakeContext(session, sent5), CancellationToken.None);
            Check.Equal("Client110EquipmentSpecificitySucceeded", res5.Outcome);
            var n2432Reset = sent5.Single(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.EquipmentSpecificityNoticeOpcode);
            Check.Equal(207, n2432Reset.Body.Length);
            Check.Equal(240u, BinaryPrimitives.ReadUInt32LittleEndian(n2432Reset.Body.AsSpan(0, 4)));
            Check.Equal((byte)0, n2432Reset.Body[4]);
            Check.Equal((byte)0, n2432Reset.Body[5]);
            var n2265Reset = sent5.Single(p => p.Class == 0 && p.Opcode == Client110EntryPackets.FameUpdateNoticeOpcode);
            Check.Equal(baseFame, BinaryPrimitives.ReadUInt32LittleEndian(n2265Reset.Body.AsSpan(4, 4)));
        }
        finally
        {
            LocalActorProjection.Client110FameResolver = prevFameResolver;
            LocalActorProjection.Client110GrowthCatalogResolver = prevGrowthResolver;
        }
    }

    private static async Task WornSeonUpgradeAndGrowthAutoSyncN2432Flow()
    {
        var catalog = new SpecificityTestCatalog(Client110EquipmentSpecificityTable.Default);
        var fameCatalog = Client110FameCatalog.FromScriptText(
            "[equipment specificity fame value]\n120 60 60 60 60\n[/equipment specificity fame value]", catalog);

        var prevFameResolver = LocalActorProjection.Client110FameResolver;
        var prevGrowthResolver = LocalActorProjection.Client110GrowthCatalogResolver;
        LocalActorProjection.Client110FameResolver = (acc, ch, ast) => fameCatalog.ComputeFame(acc, ch, ast);
        LocalActorProjection.Client110GrowthCatalogResolver = () => catalog;
        try
        {
            ulong max105Exp = catalog.ExpForLevel(80, isSeon110: false);
            var worn105 = MakeEquipment(3, 14, 100051112u, 14, 105, max105Exp);
            var bagMaterial = MakeEquipment(0, 9, 100051113u, 14, 110, catalog.ExpForLevel(20, isSeon110: true));

            var store = new InMemorySpecificityStore();
            ICommandExecutor chain = new LocalClient110GrowthExecutor(store, catalog, new SeedInnerExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 77);
            await using var session = new GameSession(89, chain);
            var (account, assets) = BuildTownSessionState(session.Id, [worn105, bagMaterial]);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedCommand(account, assets), CancellationToken.None);

            var handlers = Client110GrowthModule.BuildCommandHandlers();

            // 1) C2134 穿戴槽 14 105->110 升神 -> 自动推 N2432(totalOptionLevel=1)
            var sentSeon = new List<WirePacket>();
            byte[] c2134Body = new PacketWriter(13 + 3).Raw(new byte[13]).U8(3).U16(14).Bytes();
            var seonPacket = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1,
                Client110EquipmentBookPackets.SeonUpgradeOpcode, 10, false, c2134Body, c2134Body);
            var seonRes = await handlers[Client110EquipmentBookPackets.SeonUpgradeOpcode]
                .HandleAsync(seonPacket, MakeContext(session, sentSeon), CancellationToken.None);
            Check.Equal("Client110SeonUpgradeSucceeded", seonRes.Outcome);

            var n2432AfterSeon = sentSeon.Single(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.EquipmentSpecificityNoticeOpcode);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2432AfterSeon.Body.AsSpan(0, 4)));

            // 2) C2012 穿戴槽 14 吃掉背包 110 仙 20 材料 -> 自动推 N2432(totalOptionLevel >= 20)
            var sentGrow = new List<WirePacket>();
            byte[] c2012Body = new PacketWriter(37)
                .Raw(new byte[13])
                .U8(3).U16(14).U32(100051113u)
                .U16(9).U32(100051113u)
                .U8(0).U16(0).U32(0).U32(0)
                .Bytes();
            var growPacket = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1,
                Client110GrowthPackets.OptionGrowthOpcode, 11, false, c2012Body, c2012Body);
            var growRes = await handlers[Client110GrowthPackets.OptionGrowthOpcode]
                .HandleAsync(growPacket, MakeContext(session, sentGrow), CancellationToken.None);
            Check.Equal("Client110OptionGrowthSucceeded", growRes.Outcome);

            var n2432AfterGrow = sentGrow.Single(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.EquipmentSpecificityNoticeOpcode);
            uint grownLevel = BinaryPrimitives.ReadUInt32LittleEndian(n2432AfterGrow.Body.AsSpan(0, 4));
            Check.True(grownLevel >= 20u, $"Expected grown Seon level >= 20, got {grownLevel}");
        }
        finally
        {
            LocalActorProjection.Client110FameResolver = prevFameResolver;
            LocalActorProjection.Client110GrowthCatalogResolver = prevGrowthResolver;
        }
    }

    private static void AssertAlignedSpec36(ReadOnlySpan<byte> slice, LocalEquipmentSpecificityView expected)
    {
        Check.Equal(expected.TotalOptionLevel, BinaryPrimitives.ReadUInt32LittleEndian(slice[..4]));
        Check.Equal(expected.Category, slice[4]);
        Check.Equal((byte)0, slice[5]);
        Check.Equal((byte)0, slice[6]);
        Check.Equal((byte)0, slice[7]);
        Check.Equal(expected.SelectedCount, slice[8]);
        Check.Equal((byte)0, slice[9]);
        Check.Equal((byte)0, slice[10]);
        Check.Equal((byte)0, slice[11]);
        Check.Equal(expected.Slot0, BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(12, 4)));
        Check.Equal(expected.Slot1, BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(16, 4)));
        Check.Equal(expected.Slot2, BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(20, 4)));
        Check.Equal(expected.Slot3, BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(24, 4)));
        Check.Equal(expected.Slot4, BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(28, 4)));
        Check.Equal(expected.Slot5, BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(32, 4)));
    }

    private static WirePacket BuildC2137Packet(
        ushort seq, byte category, byte selectedCount,
        uint s0, uint s1, uint s2, uint s3, uint s4, uint s5)
    {
        byte[] body = new PacketWriter(39)
            .Raw(new byte[13])
            .U8(category)
            .U8(selectedCount)
            .U32(s0).U32(s1).U32(s2).U32(s3).U32(s4).U32(s5)
            .Bytes();
        return new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1,
            Client110GrowthPackets.EquipmentSpecificitySaveOpcode, seq, false, body, body);
    }

    private static RouteContext MakeContext(GameSession session, List<WirePacket> sent)
        => new(
            session,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

    private static LocalItemAsset MakeEquipment(
        byte location, ushort slot, uint templateId, ushort wornSlot, byte minLevel, ulong optionExp)
    {
        var template = new LocalItemTemplate(templateId, LocalItemKind.Equipment, 9, 64, wornSlot, 1, 35, minLevel, ushort.MaxValue, HashB)
        { WornSlotIsNative = true };
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2, 4), templateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6, 4), 123_456u);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11, 2), 35);
        var attrs = new LocalItemAttributes(123_456u, 35)
        { Epic110Options = new LocalEpic110OptionState(optionExp, 1, 2, 3, 4) };
        return new LocalItemAsset(Guid.NewGuid(), template, 1, location, slot, attrs, raw.ToImmutableArray(), []);
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) BuildTownSessionState(
        Guid owner,
        LocalItemAsset[] items,
        long gold = 10_000_000L)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 50000, ["mp_max"] = 50000, ["strength"] = 500, ["vitality"] = 400, ["intelligence"] = 350, ["spirit"] = 300,
            ["fire_resistance"] = 0, ["water_resistance"] = 0, ["dark_resistance"] = 0, ["light_resistance"] = 0,
            ["inventory_limit"] = 50000, ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10,
            ["move_speed"] = 1000, ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500, ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var prog = new LocalProgressionState(0, 50, 0, 0, 100, 156, 20261129, 50000, 50000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)],
            prog,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var worn = items.Where(i => i.Location == 3).ToImmutableArray();
        var hero = new LocalCharacter(101, 0, "SpecHero", 0, 110, 1_700_000_000, 1, stats, 38, 0, 300, 200, 0, 0, HashA)
        { Gameplay = profile, Worn = worn };
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, LocalEntryPhase.TownReady, [hero], hero, Cera: 50000);
        var assets = new LocalAssetsSnapshot(owner, 1, hero.Id, 1, [])
        {
            Items = items.ToImmutableArray(),
            Gold = gold,
            Coin = 10,
            Cera = 50000,
            BagExpansion = 24
        };
        return (account, assets);
    }

    private sealed record SeedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState? Dungeon = null) : SessionCommand;

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState? Dungeon = null) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => Dungeon is null ? [Account, Assets] : [Account, Assets, Dungeon];
    }

    private sealed class SeedInnerExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets, seed.Dungeon)));
            return ValueTask.FromResult(new CommandEffect("Unhandled"));
        }
    }

    private sealed class SpecificityTestCatalog(Client110EquipmentSpecificityTable table) : ILocalClient110GrowthCatalog
    {
        private readonly Client110GrowthCatalog _inner = Client110GrowthCatalog.Default;

        public ulong Lv75Exp => _inner.Lv75Exp;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => _inner.ExpForLevel(level, isSeon110);
        public int LevelForExp(ulong exp, bool isSeon110 = false) => _inner.LevelForExp(exp, isSeon110);
        public ulong MaxExp(bool isSeon110 = false) => _inner.MaxExp(isSeon110);
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => ImmutableArray<ushort>.Empty;
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => null;
        public Client110GrowthEquipmentMeta? InspectEquipment(uint templateId) => templateId switch
        {
            100109999u => new Client110GrowthEquipmentMeta(true, MinimumLevel: 105, IsInviolability: true),
            100051113u => new Client110GrowthEquipmentMeta(true, MinimumLevel: 110),
            100051112u => new Client110GrowthEquipmentMeta(true, MinimumLevel: 105),
            _ => new Client110GrowthEquipmentMeta(true, MinimumLevel: 110)
        };
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => templateId == 100051113u
            ? new LocalItemTemplate(100051113u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 110, ushort.MaxValue, HashB) { WornSlotIsNative = true }
            : null;
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed) => null;
        public Client110EquipmentSpecificityTable GetEquipmentSpecificityTable() => table;
        public Client110SeonUpgradeRule? FindSeonUpgrade(uint sourceTemplateId) => sourceTemplateId == 100051112u
            ? new Client110SeonUpgradeRule(100051112u, 100051113u, _inner.ExpForLevel(80, isSeon110: false), 0, ImmutableArray<Client110MaterialRequirement>.Empty)
            : null;
    }

    private sealed class InMemorySpecificityStore : ILocalAssetsStore
    {
        private LocalAccountSnapshot? _account;
        private LocalAssetsSnapshot? _assets;

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            _account = account;
            _assets = assets;
        }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(_assets ?? throw new InvalidOperationException("Store not seeded"));

        public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthAsync(
            LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,
            LocalClient110GrowthPlan plan,
            CancellationToken token)
        {
            LocalClient110GrowthRules.ValidatePlan(expected, before, plan);
            var nextAssets = plan.Assets with { Revision = before.Revision + 1 };
            var nextChar = plan.Character with { Revision = nextAssets.Revision, Worn = nextAssets.Worn };
            var nextChars = expected.Characters.Select(c => c.Id == nextChar.Id ? nextChar : c).ToImmutableArray();
            var nextAccount = expected with { Characters = nextChars, Selected = nextChar };
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new PreparedWrite(this, nextAccount, nextAssets));
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(
            LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,
            CancellationToken token)
            => throw new NotSupportedException();

        private sealed class PreparedWrite(
            InMemorySpecificityStore owner,
            LocalAccountSnapshot account,
            LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit()
            {
                owner._account = account;
                owner._assets = assets;
            }
            public void Dispose() { }
        }
    }
}
