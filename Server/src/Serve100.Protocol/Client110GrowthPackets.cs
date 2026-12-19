using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110OptionGrowthRequest(
    byte TargetList,
    ushort TargetSlot,
    uint TargetItemId,
    ushort MaterialSlot,
    uint MaterialItemId,
    byte GrowType,
    ushort TicketSlot,
    uint IsPerfectOrTransfer);

public sealed record Client110OptionTransmitRequest(
    byte TargetList,
    ushort TargetSlot,
    uint TargetItemId,
    byte TargetOptionSlot,
    ushort MaterialSlot,
    uint MaterialItemId,
    byte MaterialOptionSlot,
    ushort TicketSlot,
    uint DictionaryOptionId);

public sealed record Client110EquipChangeRequest(
    int[] NewEquipSlots,
    int[] NewEquipItemIds,
    byte TicketList,
    int TicketSlot);

public sealed record Client110OptionLotteryRequest(
    byte TargetList,
    ushort TargetSlot,
    uint TargetItemId,
    byte LockedOptionMask);

public sealed record Client110OptionLevelLotteryRequest(
    byte TargetList,
    ushort TargetSlot,
    uint TargetItemId);

public sealed record Client110MistGearExchangeRequest(
    uint SourceSlot,
    uint SourceItemId,
    byte SourceList,
    uint TargetItemId,
    uint ExchangeType,
    uint Option0,
    uint Option1,
    uint Option2,
    uint Option3,
    byte ExtraOptionFlag);

public sealed record Client110CollectionExtractRequest(uint ItemId, uint Slot);
public sealed record Client110CollectionCollectRequest(uint GroupId, uint OptionId, uint ExchangeCount);
public sealed record Client110EquipmentSpecificitySaveRequest(
    byte Category,
    byte SelectedCount,
    uint Slot0,
    uint Slot1,
    uint Slot2,
    uint Slot3,
    uint Slot4,
    uint Slot5);

public sealed record Client110WeaponCloneTransformRequest(
    uint TransformMode,
    byte TicketList,
    ushort TicketSlot,
    uint TicketItemId,
    byte SelectedAbilityIndex,
    uint SelectedTargetTemplateId,
    byte AvatarList,
    ushort AvatarSlot,
    uint SourceAvatarTemplateId);

/// <summary>
/// 110CN 5 大核心养成系统精确线缆编解码器（全部基于 110CN DNF.exe 实证）：
/// - C2012 (37B) / ACK2012 (2B成 / 3B败): 装备属性成长、成长券、完美成长券、属性等级转移
/// - C2013 (38B) / ACK2013 (1B成 / 3B败): 装备属性传送与图鉴传送
/// - C2082 (130B) / ACK2082 (1B成 / 11B败!): 装备一键转移券
/// - C2053 (21B) / C2054 (20B) / ACK (1B成 / 3B败) + N2429 (4B): 扭曲的次元晶体词条洗练
/// - C1561 (34B) / ACK1561 (13B成! / 15B败!): 星辰百变装备兑换券与属性转换
/// - C2135 (8B) / C2136 (12B): 定制属性图鉴提取与收集
/// - C1978 (36B) / ACK1978 (7B成 / 3B败): 稀有克隆武器装扮变换器（精致/完美）
/// </summary>
public sealed record Client110BakalWeaponEffectRequest(byte TargetList, ushort TargetSlot, ushort TicketSlot);

public static class Client110GrowthPackets
{
    public const ushort MistGearExchangeOpcode = 1561;
    public const ushort WeaponCloneTransformOpcode = 1978;
    public const ushort SkinCloneTransformOpcode = 2158;
    public const ushort OptionGrowthOpcode = 2012;
    public const ushort OptionTransmitOpcode = 2013;
    public const ushort OptionLotteryOpcode = 2053;
    public const ushort OptionLevelLotteryOpcode = 2054;
    public const ushort EquipChangeOpcode = 2082;
    public const ushort CollectionExtractOpcode = 2135;
    public const ushort CollectionCollectOpcode = 2136;
    public const ushort EquipmentSpecificitySaveOpcode = 2137;
    public const ushort OptionLotteryCountNoticeOpcode = 2429;
    public const ushort CustomOptionCollectionNoticeOpcode = 2431;
    public const ushort EquipmentSpecificityNoticeOpcode = 2432;

    public const int OptionGrowthRequestBytes = 37;
    public const int OptionTransmitRequestBytes = 38;
    public const int EquipChangeRequestBytes = 130;
    public const int OptionLotteryRequestBytes = 21;
    public const int OptionLevelLotteryRequestBytes = 20;
    public const int MistGearExchangeRequestBytes = 34;
    public const int CollectionExtractRequestBytes = 8;
    public const int CollectionCollectRequestBytes = 12;
    public const int EquipmentSpecificitySaveRequestBytes = 39;
    public const int EquipmentSpecificityNoticeSlotPairs = 25;
    public const int EquipmentSpecificityNoticeBytes =
        4 + 1 + 1 + EquipmentSpecificityNoticeSlotPairs * 8 + 1; // 34.3.5.6: 207B
    public const int WeaponCloneTransformRequestBytes = 36;

    // C2012 (0x141140313 / 0x14114057e): 13B hdr + U8 + U16 + U32 + U16 + U32 + U8 + U16 + U32 + U32 = 37B.
    public static Client110OptionGrowthRequest ReadOptionGrowth110(ReadOnlySpan<byte> body)
    {
        if (body.Length < OptionGrowthRequestBytes)
            throw new ProtocolException($"110CN C2012 option growth request requires {OptionGrowthRequestBytes} bytes");
        ValidateTrailingZeroPadding(body, OptionGrowthRequestBytes, 15, "C2012");
        var r = new PacketReader(body[..OptionGrowthRequestBytes]);
        _ = r.Raw(13);
        byte targetList = r.U8();
        ushort targetSlot = r.U16();
        uint targetItemId = r.U32();
        ushort materialSlot = r.U16();
        uint materialItemId = r.U32();
        byte growType = r.U8();
        ushort ticketSlot = r.U16();
        _ = r.U32(); // reserved = 0
        uint isPerfectOrTransfer = r.U32();
        if (targetList is not (0 or 3) || growType is not (0 or 2))
            throw new ProtocolException("110CN C2012 target list or grow type is unsupported");
        return new Client110OptionGrowthRequest(
            targetList, targetSlot, targetItemId, materialSlot, materialItemId, growType, ticketSlot, isPerfectOrTransfer);
    }

    // ACK 2012 (0x143f5bde0): U8(1) + U8(resultFlag) = 2B; failure = 3B.
    public static byte[] OptionGrowthAccepted2(byte resultFlag = 0) => [1, resultFlag];
    public const ushort BakalWeaponEffectOpcode = 2152;
    public const int BakalWeaponEffectRequestBytes = 18;
    public const byte BakalWeaponEffectFlag = 0x04;

    public static Client110BakalWeaponEffectRequest ReadBakalWeaponEffect(ReadOnlySpan<byte> body)
    {
        // The native sender copies 18 bytes and only initializes bytes 13..17 for this action.
        if (body.Length is not (BakalWeaponEffectRequestBytes or 20))
            throw new ProtocolException("110CN C2152 requires 18 bytes or its Xor32-padded 20-byte body");
        ValidateTrailingZeroPadding(body, BakalWeaponEffectRequestBytes, 2, "C2152");
        return new(body[13], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(14, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(16, 2)));
    }

    public static byte[] Rejected3B(ushort error = 19) => Client110FestivalItemsPackets.Rejected3B(error);

    // C2013 (0x141140465): 13B hdr + U8 + U16 + U32 + U8 + U16 + U32 + U8 + U16 + U32 + U32 = 38B.
    public static Client110OptionTransmitRequest ReadOptionTransmit110(ReadOnlySpan<byte> body)
    {
        if (body.Length < OptionTransmitRequestBytes)
            throw new ProtocolException($"110CN C2013 option transmit request requires {OptionTransmitRequestBytes} bytes");
        ValidateTrailingZeroPadding(body, OptionTransmitRequestBytes, 15, "C2013");
        var r = new PacketReader(body[..OptionTransmitRequestBytes]);
        _ = r.Raw(13);
        byte targetList = r.U8();
        ushort targetSlot = r.U16();
        uint targetItemId = r.U32();
        byte targetOptionSlot = r.U8();
        ushort materialSlot = r.U16();
        uint materialItemId = r.U32();
        byte materialOptionSlot = r.U8();
        ushort ticketSlot = r.U16();
        _ = r.U32(); // zero
        uint dictionaryOptionId = r.U32();
        if (targetList is not (0 or 3) || targetOptionSlot > 3 || (dictionaryOptionId == 0 && materialOptionSlot > 3))
            throw new ProtocolException("110CN C2013 target list or option slot is out of range");
        return new Client110OptionTransmitRequest(
            targetList, targetSlot, targetItemId, targetOptionSlot, materialSlot, materialItemId, materialOptionSlot, ticketSlot, dictionaryOptionId);
    }

    // ACK 2013 (0x143f62f40): U8(1) = 1B; failure = 3B.
    public static byte[] OptionTransmitAccepted1() => [1];

    // C2082 (0x1409d9d30): 13B hdr + I32[14](slots) + I32[14](itemIds) + U8(ticketList) + I32(ticketSlot) = 130B.
    public static Client110EquipChangeRequest ReadEquipChange110(ReadOnlySpan<byte> body)
    {
        if (body.Length < EquipChangeRequestBytes)
            throw new ProtocolException($"110CN C2082 equip change request requires {EquipChangeRequestBytes} bytes");
        ValidateTrailingZeroPadding(body, EquipChangeRequestBytes, 15, "C2082");
        var r = new PacketReader(body[..EquipChangeRequestBytes]);
        _ = r.Raw(13);
        int[] slots = new int[14];
        for (int i = 0; i < 14; i++) slots[i] = r.I32();
        int[] itemIds = new int[14];
        for (int i = 0; i < 14; i++) itemIds[i] = r.I32();
        byte ticketList = r.U8();
        int ticketSlot = r.I32();
        if (ticketList != 0 || ticketSlot < 0)
            throw new ProtocolException("110CN C2082 ticket container or slot is invalid");
        return new Client110EquipChangeRequest(slots, itemIds, ticketList, ticketSlot);
    }

    // ACK 2082 (0x1409d6cc0): success = 1B U8(1); FAILURE MUST BE 11B = U8(0) + U16(err) + U32(arg1) + U32(arg2)!
    public static byte[] EquipChangeAccepted1() => [1];
    public static byte[] EquipChangeRejected11(ushort error = 19, uint arg1 = 0, uint arg2 = 0)
        => new PacketWriter(11).U8(0).U16(error).U32(arg1).U32(arg2).Bytes();

    // C2053 (0x140df6f3c): 13B hdr + U8(list) + U16(slot) + U32(itemId) + U8(lockedMask) = 21B.
    public static Client110OptionLotteryRequest ReadOptionLottery110(ReadOnlySpan<byte> body)
    {
        if (body.Length < OptionLotteryRequestBytes)
            throw new ProtocolException($"110CN C2053 option lottery request requires {OptionLotteryRequestBytes} bytes");
        ValidateTrailingZeroPadding(body, OptionLotteryRequestBytes, 15, "C2053");
        var r = new PacketReader(body[..OptionLotteryRequestBytes]);
        _ = r.Raw(13);
        byte targetList = r.U8();
        ushort targetSlot = r.U16();
        uint targetItemId = r.U32();
        byte lockedMask = r.U8();
        if (targetList is not (0 or 3) || (lockedMask & ~0x0F) != 0)
            throw new ProtocolException("110CN C2053 option lottery parameters are invalid");
        return new Client110OptionLotteryRequest(targetList, targetSlot, targetItemId, lockedMask);
    }

    // C2054 (0x140df70f4): 13B hdr + U8(list) + U16(slot) + U32(itemId) = 20B.
    public static Client110OptionLevelLotteryRequest ReadOptionLevelLottery110(ReadOnlySpan<byte> body)
    {
        if (body.Length < OptionLevelLotteryRequestBytes)
            throw new ProtocolException($"110CN C2054 option level lottery request requires {OptionLevelLotteryRequestBytes} bytes");
        ValidateTrailingZeroPadding(body, OptionLevelLotteryRequestBytes, 15, "C2054");
        var r = new PacketReader(body[..OptionLevelLotteryRequestBytes]);
        _ = r.Raw(13);
        byte targetList = r.U8();
        ushort targetSlot = r.U16();
        uint targetItemId = r.U32();
        if (targetList is not (0 or 3))
            throw new ProtocolException("110CN C2054 option level lottery list is invalid");
        return new Client110OptionLevelLotteryRequest(targetList, targetSlot, targetItemId);
    }

    // ACK 2053 (0x140deae40) & ACK 2054 (0x140deaed0): U8(1) = 1B; failure = 3B.
    public static byte[] OptionLotteryAccepted1() => [1];

    // NOTI 2429 (0x143fe1ac0): U32(pityOrCount) = 4B.
    public static byte[] OptionLotteryCountNotice4(uint value)
        => new PacketWriter(4).U32(value).Bytes();

    // C1561 (0x140974a90, NO 13B header): U32(srcSlot) + U32(srcItemId) + U8(srcList) + U32(targetItemId) + U32(type) + 4*U32(opts) + U8(flag) = 34B.
    public static Client110MistGearExchangeRequest ReadMistGearExchange110(ReadOnlySpan<byte> body)
    {
        if (body.Length < MistGearExchangeRequestBytes)
            throw new ProtocolException($"110CN C1561 mistgear exchange request requires {MistGearExchangeRequestBytes} bytes");
        ValidateTrailingZeroPadding(body, MistGearExchangeRequestBytes, 15, "C1561");
        var r = new PacketReader(body[..MistGearExchangeRequestBytes]);
        uint srcSlot = r.U32();
        uint srcItemId = r.U32();
        byte srcList = r.U8();
        uint targetItemId = r.U32();
        uint exchangeType = r.U32();
        uint opt0 = r.U32();
        uint opt1 = r.U32();
        uint opt2 = r.U32();
        uint opt3 = r.U32();
        byte extraFlag = r.U8();
        if (srcList is not (0 or 3) || targetItemId is 0 or > int.MaxValue)
            throw new ProtocolException("110CN C1561 mistgear exchange arguments are invalid");
        return new Client110MistGearExchangeRequest(
            srcSlot, srcItemId, srcList, targetItemId, exchangeType, opt0, opt1, opt2, opt3, extraFlag);
    }

    // ACK 1561 (0x143f7fcd0): UNCONDITIONALLY reads 3x U32 before testing result!
    // Success = 13B: U8(1) + U32(exchangeType) + U32(newItemId) + U32(newSlot)
    // Failure = 15B: U8(0) + U16(errCode) + U32(exchangeType) + U32(0) + U32(0)
    public static byte[] MistGearExchangeAccepted13(uint exchangeType, uint newItemId, uint newSlot)
        => new PacketWriter(13).U8(1).U32(exchangeType).U32(newItemId).U32(newSlot).Bytes();

    public static byte[] MistGearExchangeRejected15(ushort error = 19, uint exchangeType = 10)
        => new PacketWriter(15).U8(0).U16(error).U32(exchangeType).U32(0).U32(0).Bytes();

    // C2135 (0x140983b40, NO 13B header): U32(itemId) + U32(slot) = 8B; ACK = 1B / 3B.
    public static Client110CollectionExtractRequest ReadCollectionExtract110(ReadOnlySpan<byte> body)
    {
        if (body.Length < CollectionExtractRequestBytes)
            throw new ProtocolException("110CN C2135 collection extract request requires 8 bytes");
        ValidateTrailingZeroPadding(body, CollectionExtractRequestBytes, 15, "C2135");
        return new Client110CollectionExtractRequest(
            BinaryPrimitives.ReadUInt32LittleEndian(body[..4]),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)));
    }

    public static byte[] CollectionExtractAccepted1() => [1];

    // C2136 (0x1409839c0, NO 13B header): U32(groupId: 14..25) + U32(optionId) + U32(exchangeCount) = 12B;
    // ACK 2136 (0x143f8dad0): success = 9B [U8(1) + U32(rewardItemId) + U32(rewardCount)], failure = 3B.
    public static Client110CollectionCollectRequest ReadCollectionCollect110(ReadOnlySpan<byte> body)
    {
        if (body.Length < CollectionCollectRequestBytes)
            throw new ProtocolException("110CN C2136 collection collect request requires 12 bytes");
        ValidateTrailingZeroPadding(body, CollectionCollectRequestBytes, 15, "C2136");
        return new Client110CollectionCollectRequest(
            BinaryPrimitives.ReadUInt32LittleEndian(body[..4]),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8, 4)));
    }

    public static byte[] CollectionCollectAccepted9(uint rewardItemId = 0, uint rewardCount = 0)
        => new PacketWriter(9).U8(1).U32(rewardItemId).U32(rewardCount).Bytes();

    // NOTI 2431 (0x144008da0 -> 0x1413f2cb0 -> 0x1413f1e80):
    // U32(groupCount) + groupCount * [U32(groupId: 14..23, 25) + U32(optionCount) + optionCount * [U32(optionId) + U32(count)]].
    // Empty notice (4B zero) still triggers 0x1413f1e80 to initialize all 11 PVF equipment groups with count=0.
    public static byte[] CustomOptionCollectionNotice(
        IReadOnlyList<(uint GroupId, IReadOnlyList<(uint OptionId, uint Count)> Options)>? groups)
    {
        if (groups is null || groups.Count == 0)
            return [0, 0, 0, 0];

        int totalBytes = 4;
        foreach (var (_, options) in groups)
            totalBytes = checked(totalBytes + 8 + options.Count * 8);

        var writer = new PacketWriter(totalBytes).U32(checked((uint)groups.Count));
        foreach (var (groupId, options) in groups)
        {
            writer.U32(groupId).U32(checked((uint)options.Count));
            foreach (var (optionId, count) in options)
                writer.U32(optionId).U32(count);
        }
        return writer.Bytes();
    }

    // C2137 (0x859, slot=9 TweakedAnubis bs=16B, DNF.exe 0x49fed0 <- 0x8f7aa0):
    // 13B stack header (ignored) + U8(category) + U8(selectedCount) + 6 * U32(slot0..slot5) = 39B.
    public static Client110EquipmentSpecificitySaveRequest ReadEquipmentSpecificitySave110(ReadOnlySpan<byte> body)
    {
        if (body.Length < EquipmentSpecificitySaveRequestBytes)
            throw new ProtocolException($"110CN C2137 equipment specificity request requires {EquipmentSpecificitySaveRequestBytes} bytes");
        ValidateTrailingZeroPadding(body, EquipmentSpecificitySaveRequestBytes, 15, "C2137");
        var r = new PacketReader(body[..EquipmentSpecificitySaveRequestBytes]);
        _ = r.Raw(13);
        byte category = r.U8();
        byte selectedCount = r.U8();
        uint slot0 = r.U32();
        uint slot1 = r.U32();
        uint slot2 = r.U32();
        uint slot3 = r.U32();
        uint slot4 = r.U32();
        uint slot5 = r.U32();
        r.End();
        return new Client110EquipmentSpecificitySaveRequest(category, selectedCount, slot0, slot1, slot2, slot3, slot4, slot5);
    }

    // ACK2137 (0x859, DNF.exe 0x49b5f0): success = 1B [1], failure = 3B [0, errLo, errHi].
    public static byte[] EquipmentSpecificitySaveAccepted1() => [1];

    // NOTI 2432 (0x980, slot=10 Xor32, 34.3.5.6 DNF.exe 0x714390):
    // Fixed 207B: U32(totalOptionLevel) + U8(category) + U8(selectedCount)
    // + 25 * 8B pairs + U8(flag).
    public static byte[] EquipmentSpecificityNotice(LocalEquipmentSpecificityView spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var writer = new PacketWriter(EquipmentSpecificityNoticeBytes)
            .U32(spec.TotalOptionLevel)
            .U8(spec.Category)
            .U8(spec.SelectedCount);
        for (int i = 0; i < EquipmentSpecificityNoticeSlotPairs; i++)
            writer.U32(0).U32(0);
        return writer.U8(0).Bytes();
    }

    // C1978 (0x140e0c210): 13B hdr + U32(mode:1/2) + U8(ticketList=0) + U16(ticketSlot) + U32(ticketItemId)
    // + U8(selectedAbilityIndex) + U32(selectedTargetTemplateId) + U8(avatarList=1) + U16(avatarSlot) + U32(sourceAvatarTemplateId) = 36B.
    public static Client110WeaponCloneTransformRequest ReadWeaponCloneTransform110(ReadOnlySpan<byte> body)
    {
        if (body.Length < WeaponCloneTransformRequestBytes)
            throw new ProtocolException($"110CN C1978 weapon clone transform request requires {WeaponCloneTransformRequestBytes} bytes");
        ValidateTrailingZeroPadding(body, WeaponCloneTransformRequestBytes, 15, "C1978");
        var r = new PacketReader(body[..WeaponCloneTransformRequestBytes]);
        _ = r.Raw(13);
        uint mode = r.U32();
        byte ticketList = r.U8();
        ushort ticketSlot = r.U16();
        uint ticketItemId = r.U32();
        byte selectedAbilityIndex = r.U8();
        uint selectedTargetTemplateId = r.U32();
        byte avatarList = r.U8();
        ushort avatarSlot = r.U16();
        uint sourceAvatarTemplateId = r.U32();
        if (mode is not (1 or 2) || ticketList != 0 || avatarList != 1 || selectedAbilityIndex > 3)
            throw new ProtocolException("110CN C1978 weapon clone transform parameters are invalid");
        return new Client110WeaponCloneTransformRequest(
            mode, ticketList, ticketSlot, ticketItemId, selectedAbilityIndex, selectedTargetTemplateId,
            avatarList, avatarSlot, sourceAvatarTemplateId);
    }

    // ACK 1978 (0x143fa0f10 -> 0x140e0c6b0): U8(1) + U16(newAbilityIndex) + U32(newAvatarTemplateId) = 7B; failure = 3B.
    public static byte[] WeaponCloneTransformAccepted7(ushort newAbilityIndex, uint newAvatarTemplateId)
        => new PacketWriter(7).U8(1).U16(newAbilityIndex).U32(newAvatarTemplateId).Bytes();

    private static void ValidateTrailingZeroPadding(ReadOnlySpan<byte> body, int logicalLength, int maxPad, string label)
    {
        int extra = body.Length - logicalLength;
        if (extra == 0) return;
        if (extra < 0 || extra > maxPad || body[logicalLength..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException($"110CN {label} contains invalid trailing bytes");
    }
}
