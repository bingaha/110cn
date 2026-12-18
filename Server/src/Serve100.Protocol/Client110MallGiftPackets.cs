using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110ShopPurchaseCountRow(byte Group, uint Product, int Purchased);
public sealed record Client110CashBonusItem(uint TemplateId, uint Count);
public sealed record Client110RandomBoxSingleRequest(byte Mode, ushort BoxSlot, ushort KeySlot);
public sealed record Client110BattlePassMissionRequest(byte Action, ushort MissionId, int Argument, int VisibleSlot);

/// <summary>
/// Native 110CN mall, CERA wallet/bonus, 6-table purchase limit (ACK 707), 188B lottery/random-box
/// (ACK 27 / ACK 1122 / ACK 208), 188B special containers (N13 list=1/7/45/46), and 110CN Battle Pass
/// (N1851 419B / N1852 25B / C1767 action=2) wire codecs verified against unpacked 110CN DNF.exe.
/// </summary>
public static class Client110MallGiftPackets
{
    public const ushort LotteryOpcode = 27;                   // Native ACK 27 consumer 0x3fa7030
    public const ushort CeraWalletNoticeOpcode = 53;          // Native NOTI 53 consumer 0x3ffecf0 (13B)
    public const ushort CeraQueryOpcode = 63;                 // Native C63 producer 0x3870edd (0B)
    public const ushort CashBuyOpcode = 64;                   // Native C64 0x5612bdc / ACK 64 0x3f706e0
    public const ushort PremiumNoticeOpcode = 66;             // Native NOTI 66 consumer 0x3fcec10
    public const ushort PurchasedCodesNoticeOpcode = 68;      // Native NOTI 68 consumer 0x3fff0f0
    public const ushort PetSatietyNoticeOpcode = 103;         // Native NOTI 103 consumer 0x3fb2400 (10B)
    public const ushort CreaturesNoticeOpcode = 105;          // Native NOTI 105 consumer 0x3fd2470
    public const ushort GiftBoxUseOpcode = 160;               // Native C160 / ACK 160 consumer 0x3fa4220
    public const ushort RandomBoxSingleOpcode = 208;          // Native C208 0x43c043e / ACK 208 0x3f630a0
    public const ushort AccountCargoOpenOpcode = 305;         // Native C305 / ACK 305 0x3f8f180
    public const ushort AccountCargoUpgradeOpcode = 306;      // Native C306 / ACK 306 0x3f8f240
    public const ushort AccountCargoDepositOpcode = 307;      // Native C307 / ACK 307 0x3f8f310
    public const ushort AccountCargoWithdrawOpcode = 308;     // Native C308 / ACK 308 0x3f8f3d0
    public const ushort ContainerCargoCouponOpcode = 400;     // Native C400 0x458e2a0 / ACK 400 0x3f93fc0
    public const ushort MileageNoticeOpcode = 413;            // Native NOTI 413 consumer 0x3fe1620 (13B)
    public const ushort ContainerBagCouponOpcode = 422;       // Native C422 0x458e360 (no ACK)
    public const ushort ItemActionOpcode = 507;               // Native C507 (19B) / ACK 507
    public const ushort VipServiceNoticeOpcode = 487;          // Native NOTI 487 consumer 0x3f38660 (1B U8 vipTier 0..3)
    public const ushort CashPackageOpenOpcode = 510;          // Native C510 / ACK 510 0x3fa9130
    public const ushort CrystalContractOpcode = 527;          // Native C527 0x2a8e430 / ACK 527 0x3f964e0
    public const ushort ShopPurchaseCountOpcode = 707;        // Native C707 0x3bf123c / ACK 707 0x3f9e220
    public const ushort CeraBonusNoticeOpcode = 843;          // Native NOTI 843 consumer 0x3ffefd0 (13B)
    public const ushort CashPurchaseLimitNoticeOpcode = 851;  // Native NOTI 851 consumer 0x3fce560
    public const ushort CrystalContractNoticeOpcode = 889;    // Native NOTI 889 consumer 0x3fce600 (2B)
    public const ushort GoldExpansionNoticeOpcode = 938;      // Native NOTI 938 consumer 0x3fd0400 (1B)
    public const ushort GoldExpansionOpcode = 972;            // Native C972 0x45800e0 / ACK 972 0x3f9fd30
    public const ushort BuyCountNoticeOpcode = 1026;          // Native NOTI 1026 consumer 0x3fce420 (4B)
    public const ushort BuyCountExtraNoticeOpcode = 1037;     // Native NOTI 1037 consumer 0x3fce510 (4B)
    public const ushort RandomBoxExpandOpcode = 1122;         // Native C1122 0x43bff22 / ACK 1122 0x3f65480
    public const ushort PremiumBatchNoticeOpcode = 1755;      // Native NOTI 1755 consumer 0x4009d50
    public const ushort BattlePassMissionOpcode = 1767;       // Native C1767 0x1d0827b..0x1d083bf / ACK 1767 0x1d06d00
    public const ushort BattlePassRewardOpcode = 1768;        // Native C1768 0x1d08420 / ACK 1768 0x1d06df0
    public const ushort BattlePassSocialOpcode = 1772;        // Native C1772 0x1d084a0 / ACK 1772 0x1d06e80
    public const ushort BattlePassInfoNoticeOpcode = 1850;    // Native NOTI 1850 consumer 0x1d065e0 (21B)
    public const ushort BattlePassMissionsNoticeOpcode = 1851;// Native NOTI 1851 consumer 0x1d066f0 (419B)
    public const ushort BattlePassRewardsNoticeOpcode = 1852; // Native NOTI 1852 consumer 0x1d06ba0 (25B)
    public const ushort BattlePassExpInfoNoticeOpcode = 1863; // Native NOTI 1863 consumer 0x1d06c40 (8B)

    public const int ItemRow188Bytes = Client110AssetsPackets.ItemRowBytes;             // 188 (0xBC)
    public const int LegacyItemRowBytes = Client110AssetsPackets.LegacyItemRowBytes;    // 153 (0x99)
    public const int ShopPurchaseTableCount = 6;
    public const int ShopPurchaseCountEmptyBytes = 25;                                  // 1 + 6 * 4
    public const int LotteryAcceptedNonAvatarBytes = 1 + 2 + ItemRow188Bytes + 4;      // 1 + 2 + 199 + 4
    public const int RandomBoxExpandHeaderBytes = 15;                                   // 1 + 1 + 1 + 2*6
    public const int RandomBoxSingleHeaderBytes = 9;                                    // 1 + 1 + 1 + 2*3
    public const int BattlePassMissionsBytes = 419;                                     // 0x1A3
    public const int BattlePassMissionRowsOffset = 0x100;                               // 256
    public const int BattlePassMissionRowSlots = 13;                                    // 13 * 12B = 156B
    public const int BattlePassMissionStageOffset = 0x19C;                              // 412 (I32)
    public const int BattlePassMissionSeasonParamOffset = 0x1A0;                        // 416 (U16)
    public const int BattlePassMissionWeeklyBlockedOffset = 0x1A2;                      // 418 (U8)
    public const int BattlePassRewardsBytes = 25;                                       // 0x19 (3 * 8B + 1B)
    public const int CeraBonusNoticeBytes = 13;                                         // U8 + 3*U32
    public const int BuyCountNoticeBytes = 4;                                           // U32
    public const int PetSatietyNoticeBytes = Client110SocialPackets.PetSatietyNoticeBytes; // 10B

    // Expands a 153-byte legacy row or clones an existing 188-byte row into the 110CN 0xBC item row.
    public static byte[] ExpandItemRow188(ReadOnlySpan<byte> row153Or188)
    {
        if (row153Or188.Length == ItemRow188Bytes)
            return row153Or188.ToArray();
        if (row153Or188.Length == LegacyItemRowBytes)
            return Client110AssetsPackets.ExpandItemRow(row153Or188);
        throw new ProtocolException($"110CN item row must be {LegacyItemRowBytes} or {ItemRow188Bytes} bytes");
    }

    public static byte[] SpecialItemRow188(LocalSpecialItemView item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Client110AssetsPackets.ExpandItemRow(LocalSpecialAssetsPackets.Core(item));
    }

    // Native ACK 707 consumer (0x3f9e220):
    // U8(1) + 6 tables of [I32(count) + count * (I32(itemId) + I32(buyCount))]:
    //   0 = character new (type 0), 1 = character legacy,
    //   2 = account new (type 1),   3 = account legacy,
    //   4 = 110CN 3rd-dim new (type 3), 5 = 110CN 3rd-dim legacy.
    // Empty body is strictly 25 bytes (1 + 6 * 4).
    public static byte[] ShopPurchaseCount6Tables(IReadOnlyList<(byte Group, uint Product, int Purchased)>? counts = null)
    {
        if (counts is null || counts.Count == 0)
        {
            byte[] empty = new byte[ShopPurchaseCountEmptyBytes];
            empty[0] = 1;
            return empty;
        }

        if (counts.Count > LocalFateExchangePackets.MaximumNpcProducts
            || counts.Any(r => r.Group >= ShopPurchaseTableCount || r.Product is 0 or > int.MaxValue || r.Purchased < 0)
            || counts.Select(r => (r.Group, r.Product)).Distinct().Count() != counts.Count)
        {
            throw new ProtocolException("110CN 6-table shop purchase count projection contains invalid or duplicate rows");
        }

        var writer = new PacketWriter(ShopPurchaseCountEmptyBytes + counts.Count * 8).U8(1);
        for (byte group = 0; group < ShopPurchaseTableCount; group++)
        {
            var rows = counts.Where(r => r.Group == group).OrderBy(r => r.Product).ToArray();
            writer.I32(rows.Length);
            foreach (var row in rows)
                writer.I32(checked((int)row.Product)).I32(row.Purchased);
        }
        return writer.Bytes();
    }

    public static byte[] ShopPurchaseCount6Tables(IReadOnlyList<Client110ShopPurchaseCountRow> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        var tuples = new (byte Group, uint Product, int Purchased)[counts.Count];
        for (int i = 0; i < counts.Count; i++)
        {
            var row = counts[i] ?? throw new ProtocolException("110CN shop purchase count row cannot be null");
            tuples[i] = (row.Group, row.Product, row.Purchased);
        }
        return ShopPurchaseCount6Tables(tuples);
    }

    public static byte[] ShopPurchaseCountRejected(ushort error = 0) => new PacketWriter(3).U8(0).U16(error).Bytes();

    // Native ACK 27 consumer (0x3fa7030):
    // U8(1) + U16(sourceSlot) + Raw(188 itemRow) + [optional avatar tail: LenBytes(sockets) + LenBytes(colors) + U32(option)] + U32(reserved=0).
    // Non-avatar total length is strictly 195 bytes (1 + 2 + 188 + 4).
    public static byte[] LotteryAccepted188(
        ushort sourceSlot,
        ReadOnlySpan<byte> row153Or188,
        LocalAvatarWireDetail? avatarTail = null,
        uint reserved = 0)
    {
        if (!LocalItemUsePackets.ConsumableSlot(sourceSlot))
            throw new ProtocolException("110CN lottery source slot is outside the consumable bag");

        var writer = new PacketWriter(LotteryAcceptedNonAvatarBytes + (avatarTail is null ? 0 : 46))
            .U8(1)
            .U16(sourceSlot);
        WriteItemRow188(writer, row153Or188);
        if (avatarTail is not null)
            LocalSpecialAssetsPackets.AvatarSuffix(writer, avatarTail);
        return writer.U32(reserved).Bytes();
    }

    public static byte[] LotteryAccepted188(ushort sourceSlot, LocalCommerceItemView reward, bool material = false)
    {
        ArgumentNullException.ThrowIfNull(reward);
        bool validSlot = material
            ? reward.Slot is (>= 3 and <= 8) or (>= 65 and <= 374)
            : reward.Slot is >= 3 and <= 64;
        if (!validSlot)
            throw new ProtocolException("110CN lottery reward destination slot is invalid");
        return LotteryAccepted188(sourceSlot, LocalEquipmentSelectionPackets.NativeRow(reward));
    }

    public static byte[] LotteryAccepted188(ushort sourceSlot, LocalSpecialItemView reward)
    {
        ArgumentNullException.ThrowIfNull(reward);
        byte[] core153 = LocalSpecialAssetsPackets.Core(reward);
        return LotteryAccepted188(sourceSlot, core153, reward.Avatar);
    }

    public static byte[] LotteryRejected(ushort error = 0) => new PacketWriter(3).U8(0).U16(error).Bytes();

    // Native ACK 1122 consumer (0x3f65480, list helper 0x3f66830):
    // U8(1) + U8(mode) + U8(subFlag) + U16(openedCount) + U16(boxSlot) + U16(keySlot)
    // + U16(normalCount) + normalCount * Raw(188)
    // + U16(bonusHint) + U16(doubleCount) + doubleCount * Raw(188)
    // = 15 + 188 * (normalCount + doubleCount) bytes.
    public static byte[] RandomBoxAccepted188(
        ushort sourceSlot,
        ushort keySlot,
        ushort openedCount,
        IReadOnlyList<byte[]> normalRows153Or188,
        IReadOnlyList<byte[]>? doubleRows153Or188 = null,
        byte mode = 0,
        byte subFlag = 0,
        ushort bonusHint = 0)
    {
        ArgumentNullException.ThrowIfNull(normalRows153Or188);
        IReadOnlyList<byte[]> doubles = doubleRows153Or188 ?? [];
        if (sourceSlot is 0 or ushort.MaxValue || keySlot is 0 or ushort.MaxValue || sourceSlot == keySlot
            || openedCount is < 1 or > 100
            || normalRows153Or188.Count is < 1 or > 100 || doubles.Count > 100)
        {
            throw new ProtocolException("Invalid 110CN ACK 1122 random-box result header or reward count");
        }

        int totalRows = normalRows153Or188.Count + doubles.Count;
        var writer = new PacketWriter(RandomBoxExpandHeaderBytes + totalRows * ItemRow188Bytes)
            .U8(1)
            .U8(mode)
            .U8(subFlag)
            .U16(openedCount)
            .U16(sourceSlot)
            .U16(keySlot)
            .U16((ushort)normalRows153Or188.Count);
        for (int i = 0; i < normalRows153Or188.Count; i++)
        {
            byte[] row = normalRows153Or188[i] ?? throw new ProtocolException("110CN random-box reward row cannot be null");
            WriteItemRow188(writer, row);
        }
        writer.U16(bonusHint).U16((ushort)doubles.Count);
        for (int i = 0; i < doubles.Count; i++)
        {
            byte[] row = doubles[i] ?? throw new ProtocolException("110CN random-box double reward row cannot be null");
            WriteItemRow188(writer, row);
        }
        return writer.Bytes();
    }

    public static byte[] RandomBoxAccepted188(
        ushort sourceSlot,
        ushort keySlot,
        ushort openedCount,
        IReadOnlyList<LocalCommerceItemView> normalRewards,
        IReadOnlyList<LocalCommerceItemView>? doubleRewards = null,
        byte mode = 0,
        byte subFlag = 0,
        ushort bonusHint = 0)
    {
        ArgumentNullException.ThrowIfNull(normalRewards);
        var normalRows = new byte[normalRewards.Count][];
        for (int i = 0; i < normalRewards.Count; i++)
        {
            var reward = normalRewards[i] ?? throw new ProtocolException("110CN random-box reward cannot be null");
            if (reward.Slot is 0 or ushort.MaxValue)
                throw new ProtocolException("Invalid 110CN random-box reward slot");
            normalRows[i] = LocalEquipmentSelectionPackets.NativeRow(reward);
        }

        byte[][]? doubleRows = null;
        if (doubleRewards is { Count: > 0 })
        {
            doubleRows = new byte[doubleRewards.Count][];
            for (int i = 0; i < doubleRewards.Count; i++)
            {
                var reward = doubleRewards[i] ?? throw new ProtocolException("110CN random-box double reward cannot be null");
                if (reward.Slot is 0 or ushort.MaxValue)
                    throw new ProtocolException("Invalid 110CN random-box double reward slot");
                doubleRows[i] = LocalEquipmentSelectionPackets.NativeRow(reward);
            }
        }

        return RandomBoxAccepted188(sourceSlot, keySlot, openedCount, normalRows, doubleRows, mode, subFlag, bonusHint);
    }

    // Native ACK 208 consumer (0x3f630a0, mode 0 verified at 0x3f6312e/0x3f6313d/0x3f6320f/0x3f63218/0x3f634db):
    // U8(1) + U8(mode=0) + U8(subFlag=0) + U16(boxSlot) + U16(keySlot) + U16(count) + count * Raw(188)
    // = 9 + 188 * count bytes.
    public static byte[] FateBoxAccepted188(
        ushort sourceSlot,
        ushort keySlot,
        IReadOnlyList<byte[]> rewardRows153Or188,
        byte mode = 0,
        byte subFlag = 0)
    {
        ArgumentNullException.ThrowIfNull(rewardRows153Or188);
        if (sourceSlot is 0 or ushort.MaxValue || keySlot is 0 or ushort.MaxValue || sourceSlot == keySlot
            || rewardRows153Or188.Count is < 1 or > 100)
        {
            throw new ProtocolException("Invalid 110CN ACK 208 random-box header or reward count");
        }

        var writer = new PacketWriter(RandomBoxSingleHeaderBytes + rewardRows153Or188.Count * ItemRow188Bytes)
            .U8(1)
            .U8(mode)
            .U8(subFlag)
            .U16(sourceSlot)
            .U16(keySlot)
            .U16((ushort)rewardRows153Or188.Count);
        for (int i = 0; i < rewardRows153Or188.Count; i++)
        {
            byte[] row = rewardRows153Or188[i] ?? throw new ProtocolException("110CN ACK 208 reward row cannot be null");
            WriteItemRow188(writer, row);
        }
        return writer.Bytes();
    }

    public static byte[] FateBoxAccepted188(
        ushort sourceSlot,
        ushort keySlot,
        IReadOnlyList<LocalCommerceItemView> rewards,
        byte mode = 0,
        byte subFlag = 0)
    {
        ArgumentNullException.ThrowIfNull(rewards);
        var rows = new byte[rewards.Count][];
        for (int i = 0; i < rewards.Count; i++)
        {
            var reward = rewards[i] ?? throw new ProtocolException("110CN ACK 208 reward cannot be null");
            if (reward.Slot is 0 or ushort.MaxValue)
                throw new ProtocolException("Invalid 110CN ACK 208 reward slot");
            rows[i] = LocalEquipmentSelectionPackets.NativeRow(reward);
        }
        return FateBoxAccepted188(sourceSlot, keySlot, rows, mode, subFlag);
    }

    // Native C208 producer (0x43c043e / 0x1ef73eb): U8(mode=0) + U16(boxSlot) + U16(keySlot) = 5B (slot 12, BS=16).
    public static Client110RandomBoxSingleRequest ReadRandomBoxSingle208(ReadOnlySpan<byte> body)
    {
        var trimmed = TrimFixedC2SPadding(RandomBoxSingleOpcode, body, 5);
        if (trimmed.Length != 5)
            throw new ProtocolException("110CN C208 random-box request must be 5 bytes");
        var reader = new PacketReader(trimmed);
        byte mode = reader.U8();
        ushort boxSlot = reader.U16();
        ushort keySlot = reader.U16();
        reader.End();
        if (mode != 0 || boxSlot is 0 or ushort.MaxValue || keySlot is 0 or ushort.MaxValue || boxSlot == keySlot)
            throw new ProtocolException("Invalid 110CN C208 random-box mode or slots");
        return new Client110RandomBoxSingleRequest(mode, boxSlot, keySlot);
    }

    // Native C1122 producer (0x43bff22): 15B (slot 2, BS=16). Tolerates block-aligned zero padding when unstripped.
    public static LocalRandomBoxRequest ReadRandomBoxExpand1122(ReadOnlySpan<byte> body)
        => LocalRandomBoxPackets.Read(TrimFixedC2SPadding(RandomBoxExpandOpcode, body, 15));

    // Native N13 list=1 (0x3fdda00 -> 0x3fddd51 U16 expansion -> 0x3fde03e ReadRaw(0xbc)
    // -> 0x45c9460 LenBytes(sockets) -> 0x45c94a0 LenBytes(colors) -> 0x3fde096 ReadU32(option)).
    public static byte[] AvatarBag188(IReadOnlyList<LocalSpecialItemView> items, ushort expansion = 0)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (expansion > 520 || expansion % 8 != 0 || items.Count > 120 + expansion
            || items.Any(r => r is null || r.Slot >= 120 + expansion || r.Avatar is null || r.Pet is not null)
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
        {
            throw new ProtocolException("110CN avatar bag rows are invalid");
        }

        var writer = new PacketWriter(5 + items.Count * (ItemRow188Bytes + 46))
            .U8(1)
            .U16(expansion)
            .U16((ushort)items.Count);
        foreach (var row in items.OrderBy(r => r.Slot))
        {
            WriteItemRow188(writer, LocalSpecialAssetsPackets.Core(row));
            LocalSpecialAssetsPackets.AvatarSuffix(writer, row.Avatar!);
        }
        return writer.Bytes();
    }

    // Native N13 list=7 (0x3fdda00): U8(7) + U16(totalCount) + totalCount * Raw(188).
    public static byte[] PetBag188(IReadOnlyList<LocalSpecialItemView> items, IReadOnlyList<LocalBagItemView>? supplies = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        supplies ??= [];
        if (items.Count > 216
            || items.Any(r => r is null || r.Slot > 215 || r.Avatar is not null || (r.Slot <= 159) != (r.Pet is not null))
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
        {
            throw new ProtocolException("110CN pet/artifact bag rows are invalid");
        }
        if (supplies.Count > 56
            || supplies.Any(r => r is null || r.Slot is < 216 or > 271 || r.Equipment)
            || supplies.Select(r => r.Slot).Distinct().Count() != supplies.Count)
        {
            throw new ProtocolException("110CN pet supply rows are invalid");
        }

        var writer = new PacketWriter(3 + (items.Count + supplies.Count) * ItemRow188Bytes)
            .U8(7)
            .U16(checked((ushort)(items.Count + supplies.Count)));
        foreach (var row in items.OrderBy(r => r.Slot))
            WriteItemRow188(writer, LocalSpecialAssetsPackets.Core(row));
        foreach (var row in supplies.OrderBy(r => r.Slot))
            WriteItemRow188(writer, LocalAssetsPackets.ItemRow(row));
        return writer.Bytes();
    }

    // Native N13 list=45 (0x3fdda00): U8(45) + U16(count) + count * Raw(188).
    public static byte[] PublicCargo188(IReadOnlyList<LocalBagItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > 50
            || items.Select(row => row?.Slot).Distinct().Count() != items.Count
            || items.Any(row => row is null || row.Slot >= 50 || row.Equipment || row.CountOrQuality is 0 or > int.MaxValue))
        {
            throw new ProtocolException("110CN common inventory list=45 rows are invalid");
        }

        var writer = new PacketWriter(3 + items.Count * ItemRow188Bytes)
            .U8(45)
            .U16((ushort)items.Count);
        foreach (var row in items.OrderBy(r => r.Slot))
            WriteItemRow188(writer, LocalAssetsPackets.ItemRow(row));
        return writer.Bytes();
    }

    // Native N13 list=46 (0x3fdda00): U8(46) + U16(count) + count * Raw(188).
    public static byte[] RuneBag188(IReadOnlyList<LocalSpecialItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > 329
            || items.Any(r => r is null || r.Slot > 328 || (r.Slot >= 320 && !r.RuneStone) || !IsCompleteRuneRow(r))
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
        {
            throw new ProtocolException("110CN talisman inventory list=46 rows are invalid");
        }

        var writer = new PacketWriter(3 + items.Count * ItemRow188Bytes)
            .U8(46)
            .U16((ushort)items.Count);
        foreach (var row in items.OrderBy(r => r.Slot))
            WriteItemRow188(writer, LocalSpecialAssetsPackets.Core(row));
        return writer.Bytes();
    }

    // Native N14 list=3 avatar worn update (slots 0..11): 12 * (188B + AvatarSuffix or 188B EmptyDeleteRow).
    // Verified against N14 consumer 0x143fed210 (0x143fed4f4 ReadRaw(0xbc) + 0x143fed56d..5aa AvatarSuffix).
    public static byte[] AvatarWorn188(IReadOnlyList<LocalSpecialItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Any(r => r is null || r.Slot > 11 || r.Avatar is null || r.Pet is not null)
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
        {
            throw new ProtocolException("110CN avatar worn details are invalid");
        }

        var writer = new PacketWriter(3 + 12 * (ItemRow188Bytes + 46)).U8(3).U16(12);
        for (ushort slot = 0; slot < 12; slot++)
        {
            if (items.SingleOrDefault(r => r.Slot == slot) is { } row)
            {
                WriteItemRow188(writer, LocalSpecialAssetsPackets.Core(row));
                LocalSpecialAssetsPackets.AvatarSuffix(writer, row.Avatar!);
            }
            else
            {
                writer.Raw(Client110AssetsPackets.EmptyDeleteRow(slot));
            }
        }
        return writer.Bytes();
    }

    // Native N14 list=3 pet artifact worn update (slots 27..29), 3 * 188B.
    public static byte[] ArtifactWorn188(IReadOnlyList<LocalSpecialItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Any(r => r is null || r.Slot is < 27 or > 29 || r.Avatar is not null || r.Pet is not null)
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
        {
            throw new ProtocolException("110CN artifact worn rows are invalid");
        }

        var writer = new PacketWriter(3 + 3 * ItemRow188Bytes).U8(3).U16(3);
        for (ushort slot = 27; slot <= 29; slot++)
        {
            if (items.SingleOrDefault(r => r.Slot == slot) is { } row)
                WriteItemRow188(writer, LocalSpecialAssetsPackets.Core(row));
            else
                writer.Raw(Client110AssetsPackets.EmptyDeleteRow(slot));
        }
        return writer.Bytes();
    }

    // Native N14 list=3 pet worn update (slot 26 and optional skin slot 33), 1..2 * 188B.
    public static byte[] PetWorn188(LocalSpecialItemView? pet, LocalSpecialItemView? skin = null, bool includeSkin = false)
    {
        if (pet is not null && (pet.Slot != 26 || pet.Pet is null || pet.Avatar is not null))
            throw new ProtocolException("110CN worn creature must own slot 26 and its serial detail");
        if (skin is not null && (skin.Slot != 33 || skin.Pet is null || skin.Avatar is not null))
            throw new ProtocolException("110CN pet skin must own slot 33 and its serial detail");

        includeSkin |= skin is not null;
        var writer = new PacketWriter(3 + (includeSkin ? 2 : 1) * ItemRow188Bytes)
            .U8(3)
            .U16(includeSkin ? (ushort)2 : (ushort)1);
        if (pet is not null)
            WriteItemRow188(writer, LocalSpecialAssetsPackets.Core(pet));
        else
            writer.Raw(Client110AssetsPackets.EmptyDeleteRow(26));
        if (includeSkin)
        {
            if (skin is not null)
                WriteItemRow188(writer, LocalSpecialAssetsPackets.Core(skin));
            else
                writer.Raw(Client110AssetsPackets.EmptyDeleteRow(33));
        }
        return writer.Bytes();
    }

    // Native N14 list=3 non-avatar talisman worn update (slots 34..36), 3 * 188B.
    public static byte[] RuneWorn188(IReadOnlyList<LocalSpecialItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > 3
            || items.Any(r => r is null || r.Slot is < 34 or > 36 || r.RuneStone || !IsCompleteRuneRow(r))
            || items.Select(r => r.Slot).Distinct().Count() != items.Count)
        {
            throw new ProtocolException("110CN talisman worn slots 34..36 are invalid");
        }

        var writer = new PacketWriter(3 + 3 * ItemRow188Bytes).U8(3).U16(3);
        for (ushort slot = 34; slot <= 36; slot++)
        {
            if (items.SingleOrDefault(r => r.Slot == slot) is { } row)
                WriteItemRow188(writer, LocalSpecialAssetsPackets.Core(row));
            else
                writer.Raw(Client110AssetsPackets.EmptyDeleteRow(slot));
        }
        return writer.Bytes();
    }

    // Native N103 (0x3fb2400): 10B U32(serial) + U32(satiety) + U16(actorId).
    public static byte[] PetSatiety10(uint nativeSerial, byte satiety, ushort actorId)
        => Client110SocialPackets.PetSatiety(nativeSerial, satiety, actorId);

    // Native ACK 64 consumer (0x3f706e0): 24B base + bonusCount * [U32(templateId) + U32(count)].
    public static byte[] CashBoughtWithBonus(
        uint commodity,
        uint index = 0,
        uint lastIndex = 0,
        int category = -1,
        IReadOnlyList<Client110CashBonusItem>? bonuses = null,
        byte flag = 0)
    {
        if (commodity is 0 or uint.MaxValue || index > lastIndex || lastIndex >= 255)
            throw new ProtocolException("110CN cash buy reply cart identity or index is invalid");
        if (category is not (-1 or 0))
            throw new ProtocolException("110CN cash buy reply delivery category is unsupported");

        IReadOnlyList<Client110CashBonusItem> rows = bonuses ?? [];
        if (rows.Count > ushort.MaxValue)
            throw new ProtocolException("110CN cash buy bonus list exceeds U16 count");

        var writer = new PacketWriter(24 + rows.Count * 8)
            .U8(1)
            .U8(flag)
            .I32(category)
            .U32(commodity)
            .U32(index)
            .U32(lastIndex)
            .U32(0)
            .U16((ushort)rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var bonus = rows[i] ?? throw new ProtocolException("110CN cash buy bonus item cannot be null");
            if (bonus.TemplateId is 0 or uint.MaxValue || bonus.Count == 0)
                throw new ProtocolException("110CN cash buy bonus item identity or count is invalid");
            writer.U32(bonus.TemplateId).U32(bonus.Count);
        }
        return writer.Bytes();
    }

    // Native NOTI 843 consumer (0x3ffefd0): U8(ok=1) + Raw(12: U32(bonusType) + U32(itemIndex) + U32(itemNumber)) = 13B.
    public static byte[] CeraBonusNoticeN843(uint itemId, uint count, uint bonusType = 0)
    {
        if (itemId is 0 or uint.MaxValue || count == 0)
            throw new ProtocolException("110CN N843 bonus item identity or count is invalid");
        return new PacketWriter(CeraBonusNoticeBytes)
            .U8(1)
            .U32(bonusType)
            .U32(itemId)
            .U32(count)
            .Bytes();
    }

    // Native NOTI 1026 consumer (0x3fce420): U32(buyCount) = 4B.
    public static byte[] BuyCountNoticeN1026(uint buyCount)
        => new PacketWriter(BuyCountNoticeBytes).U32(buyCount).Bytes();

    // Native NOTI 1037 consumer (0x3fce510): U32(buyCount) = 4B.
    public static byte[] BuyCountExtraNoticeN1037(uint buyCount)
        => new PacketWriter(BuyCountNoticeBytes).U32(buyCount).Bytes();

    // Native NOTI 487 consumer (0x3f38660): 1B U8(vipTier), 0 clears, 1/2/3 equips hidden VIP item & HUD icon.
    public static byte[] VipServiceNoticeN487(byte tier)
    {
        if (tier > 3)
            throw new ProtocolException("110CN N487 VIP tier must be within 0..3");
        return [tier];
    }

    // Native NOTI 1755 consumer (0x4009d50): U8(count) + count * [U8(type) + U64(remaining)].
    public static byte[] PremiumBatchNoticeN1755(IReadOnlyList<(byte Type, ulong Remaining)>? entries = null)
    {
        IReadOnlyList<(byte Type, ulong Remaining)> list = entries ?? [];
        if (list.Count > byte.MaxValue)
            throw new ProtocolException("110CN N1755 premium batch exceeds U8 count");
        var writer = new PacketWriter(1 + list.Count * 9).U8((byte)list.Count);
        for (int i = 0; i < list.Count; i++)
            writer.U8(list[i].Type).U64(list[i].Remaining);
        return writer.Bytes();
    }

    // Native NOTI 1851 consumer (0x1d066f0) + UI readers (0x1d06f50 / 0x1d0715c / 0x6c884b / 0x6c8b5c): strictly 419 bytes (0x1A3):
    //   [0x000..0x02F]  48B  3 * 16B daily mission rows ([0..1] U16 id, [4..7] I32 progress, [8] U8 complete, [9] U8 claimed)
    //   [0x030..0x05F]  48B  3 * 16B auxiliary/weekly mission rows (zeroed in 110CN repeat-mission seasons)
    //   [0x060..0x0FF] 160B 10 * 16B season mission rows ([0..1] U16 id, [4..7] I32 progress, [8] U8 complete, [9] U8 claimed)
    //   [0x100..0x19B] 156B 13 * 12B repeat mission progress rows:
    //                        [0..1] U16(id), [2..3] U16(0), [4..7] I32(progress), [8..11] I32(claimableCount)
    //   [0x19C..0x19F]   4B  I32(weeklyGainedExp)
    //   [0x1A0..0x1A1]   2B  U16(currentWeekIndex)
    //   [0x1A2]          1B  U8(weeklyBlocked)
    public static byte[] BattlePassMissions419(
        IReadOnlyList<LocalBattlePassMissionWire> missions,
        bool weeklyBlocked,
        int stageValue = 0,
        ushort seasonParam = 0)
    {
        ArgumentNullException.ThrowIfNull(missions);
        byte[] body = new byte[BattlePassMissionsBytes];
        WriteRepeatMissionRows(body, BattlePassMissionRowsOffset, BattlePassMissionRowSlots, missions);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(BattlePassMissionStageOffset, 4), stageValue);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(BattlePassMissionSeasonParamOffset, 2), seasonParam);
        body[BattlePassMissionWeeklyBlockedOffset] = weeklyBlocked ? (byte)1 : (byte)0;
        return body;
    }

    public static byte[] BattlePassMissions419(
        IReadOnlyList<LocalBattlePassMissionWire> daily,
        IReadOnlyList<LocalBattlePassMissionWire> weekly,
        IReadOnlyList<LocalBattlePassMissionWire> season,
        bool weeklyBlocked,
        int stageValue = 0,
        ushort seasonParam = 0)
    {
        ArgumentNullException.ThrowIfNull(daily);
        ArgumentNullException.ThrowIfNull(weekly);
        ArgumentNullException.ThrowIfNull(season);
        byte[] body = new byte[BattlePassMissionsBytes];
        WriteMissionRows(body, 0x000, 16, 3, daily);
        WriteMissionRows(body, 0x060, 16, 10, season);
        WriteRepeatMissionRows(body, BattlePassMissionRowsOffset, BattlePassMissionRowSlots, weekly);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(BattlePassMissionStageOffset, 4), stageValue);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(BattlePassMissionSeasonParamOffset, 2), seasonParam);
        body[BattlePassMissionWeeklyBlockedOffset] = weeklyBlocked ? (byte)1 : (byte)0;
        return body;
    }

    private static void WriteMissionRows(
        byte[] body,
        int baseOffset,
        int stride,
        int maxSlots,
        IReadOnlyList<LocalBattlePassMissionWire> rows)
    {
        int count = Math.Min(rows.Count, maxSlots);
        for (int i = 0; i < count; i++)
        {
            var row = rows[i];
            if (row.Id == 0 || row.Progress < 0)
                throw new ProtocolException("110CN Battle Pass mission row has invalid id or progress");
            int offset = baseOffset + i * stride;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset, 2), row.Id);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset + 4, 4), row.Progress);
            body[offset + 8] = row.Complete ? (byte)1 : (byte)0;
            body[offset + 9] = row.Claimed ? (byte)1 : (byte)0;
        }
    }

    // 110CN repeat mission rows (0x100..0x19B, 13 * 12B):
    //   +0 U16 id, +2 U16 0, +4 I32 progress, +8 I32 claimableCount (verified against 0x1d066f0 & 0x6c884b).
    private static void WriteRepeatMissionRows(
        byte[] body,
        int baseOffset,
        int maxSlots,
        IReadOnlyList<LocalBattlePassMissionWire> rows)
    {
        int count = Math.Min(rows.Count, maxSlots);
        for (int i = 0; i < count; i++)
        {
            var row = rows[i];
            if (row.Id == 0 || row.Progress < 0 || row.ClaimableCount < 0)
                throw new ProtocolException("110CN Battle Pass repeat mission row has invalid id, progress or claimable count");
            int offset = baseOffset + i * 12;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset, 2), row.Id);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset + 4, 4), row.Progress);
            int claimable = row.ClaimableCount > 0 ? row.ClaimableCount : (row.Complete && !row.Claimed ? 1 : 0);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset + 8, 4), claimable);
        }
    }

    // Native NOTI 1852 consumer (0x1d06ba0) & IsClaimed (0x1d08070): strictly 25 bytes (0x19):
    //   [0..7]   4 * U16 (8B) Track 0 free reward bitmap (levels 1..50, bits 0..49)
    //   [8..15]  4 * U16 (8B) Track 1 advanced reward bitmap (levels 1..50, bits 0..49)
    //   [16..23] 4 * U16 (8B) Track 2 reserved/extended bitmap (default 0)
    //   [24]     1B           U8 tail flag (default 0)
    public static byte[] BattlePassRewards25(string legacyClaimsHex56, ulong track2Mask = 0, byte tailFlag = 0)
    {
        ArgumentNullException.ThrowIfNull(legacyClaimsHex56);
        byte[] legacy28;
        try
        {
            legacy28 = Convert.FromHexString(legacyClaimsHex56);
        }
        catch (FormatException)
        {
            throw new ProtocolException("110CN Battle Pass claims hex string is malformed");
        }

        if (legacy28.Length != 28)
            throw new ProtocolException("Legacy Battle Pass claims must decode to 28 bytes (two 14-byte tracks)");

        byte[] body = new byte[BattlePassRewardsBytes];
        legacy28.AsSpan(0, 8).CopyTo(body.AsSpan(0, 8));
        legacy28.AsSpan(14, 8).CopyTo(body.AsSpan(8, 8));
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(16, 8), track2Mask);
        body[24] = tailFlag;
        return body;
    }

    public static byte[] BattlePassRewards25(ulong freeMask, ulong paidMask, ulong track2Mask = 0, byte tailFlag = 0)
    {
        byte[] body = new byte[BattlePassRewardsBytes];
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(0, 8), freeMask);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(8, 8), paidMask);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(16, 8), track2Mask);
        body[24] = tailFlag;
        return body;
    }

    // Native C1767 producers (0x1d0827b / 0x1d082e0 / 0x1d08380): 29B (slot 3, BS=16, padded to 32B).
    // Supports 100-cap action=0 (shop visit), action=1 (single claim: arg=0 daily, 1 legacy weekly, 2 season, 3 110CN repeat),
    // and 110CN action=2 (0x1d08380 claim all completed missions, [14..28]=0).
    public static Client110BattlePassMissionRequest ReadBattlePassMission110(ReadOnlySpan<byte> body)
    {
        var trimmed = TrimFixedC2SPadding(BattlePassMissionOpcode, body, 29);
        if (trimmed.Length != 29
            || trimmed[13] > 2
            || trimmed[24] != 0
            || BinaryPrimitives.ReadInt32LittleEndian(trimmed.Slice(25, 4)) != 0)
        {
            throw new ProtocolException("Invalid 110CN Battle Pass mission request body");
        }

        byte action = trimmed[13];
        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(trimmed.Slice(14, 2));
        int argument = BinaryPrimitives.ReadInt32LittleEndian(trimmed.Slice(16, 4));
        int slot = BinaryPrimitives.ReadInt32LittleEndian(trimmed.Slice(20, 4));

        if (action == 0 && (id != 2 || argument <= 0 || slot != 0))
            throw new ProtocolException("Invalid 110CN Battle Pass shop-visit mission fields");
        if (action == 1 && (id == 0 || argument is < 0 or > 3 || slot is < 0 or > 29))
            throw new ProtocolException("Invalid 110CN Battle Pass claim mission fields");
        if (action == 2 && (argument < 0 || slot < 0))
            throw new ProtocolException("Invalid 110CN Battle Pass action=2 mission fields");

        return new Client110BattlePassMissionRequest(action, id, argument, slot);
    }

    // Native NOTI 1863 consumer (0x1d06650): strictly 8B:
    //   +0x00 U8 gaveToday
    //   +0x01 U32 receivedCount (unaligned LE)
    //   +0x05..+0x07 U8[3] milestoneClaimed[0..2] (5 / 10 / 20 received boosts)
    public static byte[] BattlePassCommunityNotice8(bool gaveToday, uint receivedCount, bool claimed0, bool claimed1, bool claimed2)
    {
        byte[] body = new byte[8];
        body[0] = gaveToday ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1, 4), receivedCount);
        body[5] = claimed0 ? (byte)1 : (byte)0;
        body[6] = claimed1 ? (byte)1 : (byte)0;
        body[7] = claimed2 ? (byte)1 : (byte)0;
        return body;
    }

    // Native ACK 1767 consumer (0x1d06d00): 17B = U8(1) + request[13..29].
    public static byte[] BattlePassMissionAcknowledged110(ReadOnlySpan<byte> request)
    {
        _ = ReadBattlePassMission110(request);
        var trimmed = TrimFixedC2SPadding(BattlePassMissionOpcode, request, 29);
        byte[] body = new byte[17];
        body[0] = 1;
        trimmed.Slice(13, 16).CopyTo(body.AsSpan(1, 16));
        return body;
    }

    // Safe variable-length zero-padding trimmer for C160 (slot 6, BS=8).
    // Strictly requires every selected itemId != 0 and != uint.MaxValue so zero block padding
    // can never masquerade as an additional itemId.
    public static int? TryGiftBoxUseLength(ReadOnlySpan<byte> body, int blockSize = 8)
    {
        if (body.Length < 6 || body.Length > 6385)
            return null;

        ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body);
        uint opens = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2, 4));
        if (!LocalItemUsePackets.ConsumableSlot(slot) || opens == 0)
            return null;

        if (body.Length == 6)
            return opens == 1 ? 6 : null;

        if (body.Length == 8)
            return body[6] == 0 && body[7] == 0 ? 8 : null;

        if (opens != 1 || body.Length < 14)
            return null;

        int maxPad = Math.Min(Math.Max(0, blockSize - 1), body.Length - 14);
        for (int pad = 0; pad <= maxPad; pad++)
        {
            if (pad > 0 && body[^pad..].IndexOfAnyExcept((byte)0) >= 0)
                break;

            int candidateLength = body.Length - pad;
            if (HasValidGiftSelectionShape(body[..candidateLength]))
                return candidateLength;
        }
        return null;
    }

    // Tolerates both already-trimmed C160 payloads and raw 8B block-padded C160 payloads.
    // Preserves every structurally valid zero-pad trim candidate so the domain owner can
    // select the unique match by PVF selection count (prevents 19B avatar ability=0 frames
    // with low IDs like 42601/41282 from being mis-trimmed into a bogus 18B count=2 shape).
    public static LocalGiftBoxUseRequest ReadGiftBoxUse110(ReadOnlySpan<byte> body)
    {
        int bs = Client110PacketCrypto.BlockSize(GiftBoxUseOpcode);
        if (body.Length >= 14)
        {
            ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body);
            uint opens = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2, 4));
            if (LocalItemUsePackets.ConsumableSlot(slot) && opens == 1)
            {
                int maxPad = Math.Min(Math.Max(0, bs - 1), body.Length - 14);
                var merged = new List<LocalGiftBoxChoiceSet>();
                var dedup = new HashSet<string>(StringComparer.Ordinal);
                for (int pad = 0; pad <= maxPad; pad++)
                {
                    if (pad > 0 && body[^pad..].IndexOfAnyExcept((byte)0) >= 0)
                        break;

                    int candidateLength = body.Length - pad;
                    if (!HasValidGiftSelectionShape(body[..candidateLength]))
                        continue;

                    var parsed = LocalCommercePackets.ReadGiftBoxUse(body[..candidateLength]);
                    foreach (var choice in parsed.Candidates)
                    {
                        string key = GiftChoiceKey(choice);
                        if (dedup.Add(key))
                            merged.Add(choice);
                    }
                }
                if (merged.Count > 0)
                    return new LocalGiftBoxUseRequest(slot, opens, body[6], body[7], false, merged.ToArray());
            }
        }
        if (TryGiftBoxUseLength(body, bs) is int logicalLength && logicalLength < body.Length)
            return LocalCommercePackets.ReadGiftBoxUse(body[..logicalLength]);
        return LocalCommercePackets.ReadGiftBoxUse(body);
    }

    private static string GiftChoiceKey(LocalGiftBoxChoiceSet choice)
    {
        var items = string.Join(",", choice.Items);
        var attrs = string.Join(",", choice.Attributes.Select(a => $"{a.TemplateId}:{a.Ability}"));
        var runes = string.Join(",", choice.Runes.Select(r => $"{r.TemplateId}:{r.First}:{r.Second}:{r.Third}"));
        return $"{items}|{attrs}|{runes}";
    }

    // Strips trailing cipher zero block padding (< BlockSize) when the transport layer has not yet trimmed it.
    public static ReadOnlySpan<byte> TrimFixedC2SPadding(ushort opcode, ReadOnlySpan<byte> body, int expectedLength)
    {
        if (body.Length == expectedLength)
            return body;
        int bs = Client110PacketCrypto.BlockSize(opcode);
        int pad = body.Length - expectedLength;
        if (expectedLength > 0 && pad > 0 && pad < bs && body.Slice(expectedLength, pad).IndexOfAnyExcept((byte)0) < 0)
            return body[..expectedLength];
        return body;
    }

    // Strips trailing cipher zero block padding for C64 non-gift shopping carts (4 + 15 * count, BS=8).
    public static ReadOnlySpan<byte> TrimCashBuyPadding(ReadOnlySpan<byte> body)
    {
        if (body.Length >= 4 && body[1] == 0 && body[2] > 0)
        {
            int expected = 4 + 15 * body[2];
            return TrimFixedC2SPadding(CashBuyOpcode, body, expected);
        }
        return body;
    }

    private static bool HasValidGiftSelectionShape(ReadOnlySpan<byte> candidate)
    {
        if (candidate.Length < 14)
            return false;

        for (int count = 1; count <= 255 && 10 + 4 * count <= candidate.Length; count++)
        {
            int at = 8 + 4 * count;
            int attributes = candidate[at];
            int runesAt = at + 1 + 5 * attributes;
            if (attributes > count || runesAt >= candidate.Length)
                continue;

            int runes = candidate[runesAt];
            if (runes > count || candidate.Length != runesAt + 1 + 16 * runes)
                continue;

            var unique = new HashSet<uint>(count);
            bool valid = true;
            for (int i = 0; i < count; i++)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(candidate.Slice(8 + 4 * i, 4));
                if (id is 0 or uint.MaxValue || !unique.Add(id))
                {
                    valid = false;
                    break;
                }
            }
            if (!valid)
                continue;

            var seen = new HashSet<uint>(Math.Max(attributes, runes));
            for (int i = 0; i < attributes; i++)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(candidate.Slice(at + 1 + 5 * i, 4));
                if (!unique.Contains(id) || !seen.Add(id))
                {
                    valid = false;
                    break;
                }
            }
            if (!valid)
                continue;

            seen.Clear();
            for (int i = 0; i < runes; i++)
            {
                int offset = runesAt + 1 + 16 * i;
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(candidate.Slice(offset, 4));
                uint first = BinaryPrimitives.ReadUInt32LittleEndian(candidate.Slice(offset + 4, 4));
                uint second = BinaryPrimitives.ReadUInt32LittleEndian(candidate.Slice(offset + 8, 4));
                uint third = BinaryPrimitives.ReadUInt32LittleEndian(candidate.Slice(offset + 12, 4));
                if (!unique.Contains(id) || !seen.Add(id)
                    || first > byte.MaxValue || second > byte.MaxValue || third > byte.MaxValue)
                {
                    valid = false;
                    break;
                }
            }
            if (valid)
                return true;
        }
        return false;
    }

    private static bool IsCompleteRuneRow(LocalSpecialItemView row)
        => row.Avatar is null
           && row.Pet is null
           && row.Core153.Length == LegacyItemRowBytes
           && (row.RuneStone ? row.QualitySeed == 1 : row.Core153.Skip(114).Take(3).All(c => c is >= 1 and <= 5));

    private static void WriteItemRow188(PacketWriter writer, ReadOnlySpan<byte> row153Or188)
    {
        if (row153Or188.Length == ItemRow188Bytes)
        {
            writer.Raw(row153Or188);
            return;
        }
        if (row153Or188.Length == LegacyItemRowBytes)
        {
            writer.Raw(Client110AssetsPackets.ExpandItemRow(row153Or188));
            return;
        }
        throw new ProtocolException($"110CN item row must be {LegacyItemRowBytes} or {ItemRow188Bytes} bytes");
    }
}
