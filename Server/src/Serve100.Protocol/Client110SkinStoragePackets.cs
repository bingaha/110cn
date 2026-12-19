using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public readonly record struct Client110SkinCargoWireEntry(uint SkinId, uint ExpiresAt);

public readonly record struct Client110SkinCargoTypeView(
    byte SkinType,
    IReadOnlyList<Client110SkinCargoWireEntry> CharacterOwned,
    IReadOnlyList<Client110SkinCargoWireEntry> AccountOwned);

public sealed record Client110SkinSelectedAllView(
    uint PartyFrame,
    uint PartyRequestFrame,
    uint CharacterInfoBg,
    uint PartyListFrame,
    IReadOnlyList<uint> SkillCutIns,
    uint DamageFont,
    IReadOnlyList<uint> EmoticonSlots,
    uint WeaponSkin,
    uint BuffDamageFont,
    uint Spray);

public readonly record struct Client110RecentAddedSkinWireEntry(byte SkinType, uint SkinId);

public sealed record Client110SkinSelectRequest(int Type, ImmutableArray<uint> Skins);

public readonly record struct Client110MakeSkinRequest(byte SkinType, uint MakeMode, byte ListType, ushort ItemSlot);

public sealed record Client110EmoticonShortcutWireEntry(uint SkinId, byte[] Keyword21);

public sealed record Client110EmoticonShortcutSaveRequest(
    ImmutableArray<Client110EmoticonShortcutWireEntry> Entries,
    bool IsAccount);

public readonly record struct Client110UseSprayRequest(int PosX, int PosY, byte Facing);

public readonly record struct Client110SprayAreaEntry(
    ushort CharacterId,
    uint SkinId,
    int TownId,
    int AreaId,
    int PosX,
    int PosY,
    byte Facing,
    uint SpraySeqId);

/// <summary>
/// Native 110CN Skin Storage (皮肤仓库) wire codecs verified against unpacked 110CN DNF.exe (ImageBase 0x140000000):
/// - N1545 (0x32ba120 -> 0x32bc2c0): ENUM_NOTIPACKET_SKIN_CARGO_INFO (single type 0..7 or mode=8 ALL -> 0,1,2,3,4,5,7)
/// - N1546 (0x32b9fb0 -> 0x32bb4b0): ENUM_NOTIPACKET_SELECT_SKIN_LIST (single type 0..7 or mode=8 ALL -> 0,1,2,3,4,6,7)
/// - N1547 (0x32b9ee0): ENUM_NOTIPACKET_RECENT_ADD_SKIN_LIST (U8 cnt + cnt*(U8 type + U32 skinId))
/// - C1565/ACK1565 (0x32bcb90 / 0x32b6430): ENUM_CMDPACKET_SELECT_SKIN (44B C2S, 45B ok / 3B err ACK, type 0..7)
/// - C1591/ACK1591 (0x2ea95b0 / 0x2ea53d0): ENUM_CMDPACKET_MAKE_SKIN (8B C2S, 1B ok / 3B err ACK)
/// - C1551/N1523 (0x32bc850 / 0x3fd3db0): ENUM_CMDPACKET_SEND_EMOTICON (4B C2S, no ACK; 6B N1523)
/// - C2038/ACK2038/N2251 (0x32bca00 / 0x32b6400 / 0x32b9da0): Instant Emoticon Shortcut (25B/entry)
/// - C2139/ACK2139/N2434 (0x32b9a70 / 0x32b6460 / 0x32ba2d0): Town Spray (22B C2S, 1B/3B ACK, 27B/entry N2434)
/// - C254/ACK254 (0x55671b0 / 0x3f74830): Change Emotion (2B C2S, 3B ok / 3B err ACK)
/// </summary>
public static class Client110SkinStoragePackets
{
    public const ushort SkinCargoInfoOpcode = 1545;          // N1545 (Slot 5 Skipjack)
    public const ushort SelectedSkinListOpcode = 1546;       // N1546 (Slot 6 Kasumi)
    public const ushort RecentAddedSkinOpcode = 1547;        // N1547 (Slot 7 HalfInitBlowfish)
    public const ushort SelectSkinOpcode = 1565;             // C1565 / ACK1565 (Slot 11 Khazad)
    public const ushort MakeSkinOpcode = 1591;               // C1591 / ACK1591 (Slot 9 TweakedAnubis)
    public const ushort SendEmoticonOpcode = 1551;           // C1551 (Slot 11 Khazad, no ACK)
    public const ushort EmoticonNoticeOpcode = 1523;         // N1523
    public const ushort EmoticonShortcutOpcode = 2038;       // C2038 / ACK2038 (Slot 8 LittleEndianXtea)
    public const ushort EmoticonShortcutNoticeOpcode = 2251; // N2251
    public const ushort UseSprayOpcode = 2139;               // C2139 / ACK2139 (Slot 11 Khazad)
    public const ushort SprayInAreaNoticeOpcode = 2434;      // N2434
    public const ushort ChangeEmotionOpcode = 254;           // C254 / ACK254 (Slot 2 CustomByteKeyRc6)

    public const byte TypePartyFrame = 0;
    public const byte TypeSkillCutIn = 1;
    public const byte TypeDamageFont = 2;
    public const byte TypeEmoticon = 3;
    public const byte TypeWeaponSkin = 4;
    public const byte TypeEmotionExpression = 5;
    public const byte TypeBuffDamageFont = 6;
    public const byte TypeSpray = 7;
    public const byte ModeAll = 8;

    public const uint DefaultPartyFrame = 20000;
    public const uint DefaultSkillCutIn = 30000;
    public const uint DefaultDamageFont = 1;
    public const uint DefaultRequestFrame = 50000;
    public const uint DefaultCharacterInfoBg = 60000;
    public const uint DefaultSpray = 70000;
    public const uint DefaultPartyListFrame = 80000;
    public const uint DefaultBuffDamageFont = 99999999;

    public const int SelectSkinRequestBytes = 44;
    public const int SelectSkinSlotCount = 10;
    public const int MakeSkinRequestBytes = 8;
    public const int SendEmoticonRequestBytes = 4;
    public const int EmoticonShortcutEntryBytes = 25;
    public const int EmoticonShortcutKeywordBytes = 21;
    public const int UseSprayRequestBytes = 22;
    public const int SprayAreaEntryBytes = 27;
    public const int ChangeEmotionRequestBytes = 2;

    // Order verified against DNF.exe N1545 (0x32ba120) and N1546 (0x32b9fb0) jump tables:
    private static readonly byte[] CargoAllOrder = [0, 1, 2, 3, 4, 5, 7];

    // ======================== N1545: Skin Cargo Owned List ========================

    public static byte[] SkinCargoSingle(Client110SkinCargoTypeView view)
    {
        if (view.SkinType > TypeSpray)
            throw new ProtocolException($"Unsupported 110CN N1545 skin type: {view.SkinType}");
        int bytes = 1 + EstimateSkinCargoBlockBytes(view);
        var writer = new PacketWriter(bytes).U8(view.SkinType);
        WriteSkinCargoBlock(writer, view);
        return writer.Bytes();
    }

    public static byte[] SkinCargoAll(IReadOnlyDictionary<byte, Client110SkinCargoTypeView> byType)
    {
        ArgumentNullException.ThrowIfNull(byType);
        int bytes = 1;
        foreach (byte type in CargoAllOrder)
        {
            bytes += byType.TryGetValue(type, out var view)
                ? EstimateSkinCargoBlockBytes(view with { SkinType = type })
                : 4;
        }
        var writer = new PacketWriter(bytes).U8(ModeAll);
        foreach (byte type in CargoAllOrder)
        {
            if (byType.TryGetValue(type, out var view))
                WriteSkinCargoBlock(writer, view with { SkinType = type });
            else
                WriteSkinCargoBlock(writer, new Client110SkinCargoTypeView(type, [], []));
        }
        return writer.Bytes();
    }

    private static int EstimateSkinCargoBlockBytes(Client110SkinCargoTypeView view)
    {
        int charStride = view.SkinType == TypeWeaponSkin ? 4 : 8;
        return checked(2 + view.CharacterOwned.Count * charStride + 2 + view.AccountOwned.Count * 8);
    }

    private static void WriteSkinCargoBlock(PacketWriter writer, Client110SkinCargoTypeView view)
    {
        int charCount = view.CharacterOwned.Count;
        int accCount = view.AccountOwned.Count;
        if (charCount > ushort.MaxValue || accCount > ushort.MaxValue)
            throw new ProtocolException("110CN N1545 skin list exceeds U16 wire count");

        writer.U16(checked((ushort)charCount));
        if (view.SkinType == TypeWeaponSkin)
        {
            // Native 0x32bc354: type==4 character-owned segment reads ONLY U32(skinId) (4B, always permanent).
            foreach (var entry in view.CharacterOwned)
                writer.U32(entry.SkinId);
        }
        else
        {
            foreach (var entry in view.CharacterOwned)
                writer.U32(entry.SkinId).U32(entry.ExpiresAt);
        }

        writer.U16(checked((ushort)accCount));
        // Native 0x32bc439: account-owned segment ALWAYS reads 8B (U32 skinId + U32 expireTime), including type==4.
        foreach (var entry in view.AccountOwned)
            writer.U32(entry.SkinId).U32(entry.ExpiresAt);
    }

    // ======================== N1546: Selected Skin List ========================

    public static byte[] SelectedSingle(byte type, Client110SkinSelectedAllView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (type > TypeSpray)
            throw new ProtocolException($"Unsupported 110CN N1546 skin type: {type}");
        int bytes = type switch
        {
            TypePartyFrame => 17,
            TypeSkillCutIn => 7 + Math.Min(view.SkillCutIns.Count, SelectSkinSlotCount) * 4,
            TypeEmoticon => 17,
            TypeEmotionExpression => 1,
            _ => 5
        };
        var writer = new PacketWriter(bytes).U8(type);
        WriteSelectedBlock(writer, type, view);
        return writer.Bytes();
    }

    public static byte[] SelectedAll(Client110SkinSelectedAllView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        // Native 0x32b9fb0 mode=8 reads strictly in order: 0, 1, 2, 3, 4, 6, 7 (skips 5).
        var writer = new PacketWriter(64 + view.SkillCutIns.Count * 4).U8(ModeAll);
        WriteSelectedBlock(writer, TypePartyFrame, view);
        WriteSelectedBlock(writer, TypeSkillCutIn, view);
        WriteSelectedBlock(writer, TypeDamageFont, view);
        WriteSelectedBlock(writer, TypeEmoticon, view);
        WriteSelectedBlock(writer, TypeWeaponSkin, view);
        WriteSelectedBlock(writer, TypeBuffDamageFont, view);
        WriteSelectedBlock(writer, TypeSpray, view);
        return writer.Bytes();
    }

    private static void WriteSelectedBlock(PacketWriter writer, byte type, Client110SkinSelectedAllView view)
    {
        switch (type)
        {
            case TypePartyFrame:
                // Native 0x32bb59a: reads strictly 4 * U32 (16B) for the 4 party-frame subtypes.
                writer.U32(view.PartyFrame)
                    .U32(view.PartyRequestFrame)
                    .U32(view.CharacterInfoBg)
                    .U32(view.PartyListFrame);
                break;

            case TypeSkillCutIn:
            {
                int count = Math.Min(view.SkillCutIns.Count, SelectSkinSlotCount);
                writer.U16(checked((ushort)count));
                for (int i = 0; i < count; i++)
                    writer.U32(view.SkillCutIns[i]);
                writer.U32(ActiveSkillCutIn(view));
                break;
            }

            case TypeDamageFont:
                writer.U32(view.DamageFont == 0 ? DefaultDamageFont : view.DamageFont);
                break;

            case TypeEmoticon:
                // Native 0x32bb8a5: fixed 4 * U32 (16B), preserving 0 for empty slots.
                for (int i = 0; i < 4; i++)
                    writer.U32(i < view.EmoticonSlots.Count ? view.EmoticonSlots[i] : 0u);
                break;

            case TypeWeaponSkin:
                writer.U32(view.WeaponSkin);
                break;

            case TypeEmotionExpression:
                // Native 0x32bbb96: type 5 has no selected-skin payload (0 bytes).
                break;

            case TypeBuffDamageFont:
                writer.U32(view.BuffDamageFont == 0 ? DefaultBuffDamageFont : view.BuffDamageFont);
                break;

            case TypeSpray:
                writer.U32(view.Spray);
                break;
        }
    }

    private static uint ActiveSkillCutIn(Client110SkinSelectedAllView view)
        => view.SkillCutIns.Count > 0 && view.SkillCutIns[0] != 0
            ? view.SkillCutIns[0]
            : DefaultSkillCutIn;

    // ======================== N1547: Recent Added Skin List ========================

    public static byte[] RecentAdded(IReadOnlyList<Client110RecentAddedSkinWireEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        int count = Math.Min(entries.Count, byte.MaxValue);
        var writer = new PacketWriter(1 + count * 5).U8(checked((byte)count));
        for (int i = 0; i < count; i++)
            writer.U8(entries[i].SkinType).U32(entries[i].SkinId);
        return writer.Bytes();
    }

    // ======================== C1565 / ACK1565: Select Skin ========================

    public static Client110SkinSelectRequest ReadSelectSkin(ReadOnlySpan<byte> body)
    {
        if (body.Length != SelectSkinRequestBytes)
            throw new ProtocolException($"110CN C1565 requires 44 bytes; actual={body.Length}");
        var reader = new PacketReader(body);
        int type = reader.I32();
        if (type is < TypePartyFrame or > TypeSpray)
            throw new ProtocolException($"Unsupported 110CN C1565 skin type: {type}");

        var builder = ImmutableArray.CreateBuilder<uint>(SelectSkinSlotCount);
        for (int i = 0; i < SelectSkinSlotCount; i++)
            builder.Add(reader.U32());
        reader.End();
        return new Client110SkinSelectRequest(type, builder.MoveToImmutable());
    }

    public static byte[] SelectSkinAccepted(int type, IReadOnlyList<uint> skins)
    {
        var writer = new PacketWriter(45).U8(1).I32(type);
        for (int i = 0; i < SelectSkinSlotCount; i++)
            writer.U32(i < skins.Count ? skins[i] : 0u);
        return writer.Bytes();
    }

    public static byte[] SelectSkinRejected(ushort errorCode = 1)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // ======================== C1591 / ACK1591: Make Weapon Skin ========================

    public static Client110MakeSkinRequest ReadMakeSkin(ReadOnlySpan<byte> body)
    {
        if (body.Length != MakeSkinRequestBytes)
            throw new ProtocolException($"110CN C1591 requires 8 bytes; actual={body.Length}");
        var reader = new PacketReader(body);
        byte skinType = reader.U8();
        uint makeMode = reader.U32();
        byte listType = reader.U8();
        ushort itemSlot = reader.U16();
        reader.End();
        return new Client110MakeSkinRequest(skinType, makeMode, listType, itemSlot);
    }

    public static byte[] MakeSkinAccepted() => [1];

    public static byte[] MakeSkinRejected(ushort errorCode = 1)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // ======================== C1551 / N1523: Send Emoticon ========================

    public static uint ReadSendEmoticon(ReadOnlySpan<byte> body)
    {
        if (body.Length != SendEmoticonRequestBytes)
            throw new ProtocolException($"110CN C1551 requires 4 bytes; actual={body.Length}");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }

    public static byte[] EmoticonNotice(ushort characterId, uint emoticonSkinId)
        => new PacketWriter(6).U16(characterId).U32(emoticonSkinId).Bytes();

    // ======================== C2038 / ACK2038 / N2251: Emoticon Shortcuts ========================

    public static int? TryEmoticonShortcutLength(ReadOnlySpan<byte> decryptedBody)
    {
        if (decryptedBody.Length < 2) return null;
        byte count = decryptedBody[0];
        if (count > 100) return null;
        int logical = 1 + count * EmoticonShortcutEntryBytes + 1;
        return logical <= decryptedBody.Length ? logical : null;
    }

    public static Client110EmoticonShortcutSaveRequest ReadEmoticonShortcutSave(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2)
            throw new ProtocolException("110CN C2038 payload is truncated");
        var reader = new PacketReader(body);
        byte count = reader.U8();
        if (count > 100 || reader.Remaining != count * EmoticonShortcutEntryBytes + 1)
            throw new ProtocolException($"110CN C2038 length mismatch: count={count}, rem={reader.Remaining}");
        var builder = ImmutableArray.CreateBuilder<Client110EmoticonShortcutWireEntry>(count);
        for (int i = 0; i < count; i++)
        {
            uint skinId = reader.U32();
            byte[] keyword = reader.Raw(EmoticonShortcutKeywordBytes).ToArray();
            builder.Add(new Client110EmoticonShortcutWireEntry(skinId, keyword));
        }
        bool isAccount = reader.U8() != 0;
        reader.End();
        return new Client110EmoticonShortcutSaveRequest(builder.MoveToImmutable(), isAccount);
    }

    public static byte[] EmoticonShortcutAccepted() => [1];

    public static byte[] EmoticonShortcutRejected(ushort errorCode = 1)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // Native N2251 (0x32b9da0): U8(flag: 0->character idx1, 1->account idx0) + U8(cnt) + cnt * Raw(25B).
    public static byte[] EmoticonShortcutNotice(bool isAccount, IReadOnlyList<Client110EmoticonShortcutWireEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        int count = Math.Min(entries.Count, 100);
        var writer = new PacketWriter(2 + count * EmoticonShortcutEntryBytes)
            .U8(isAccount ? (byte)1 : (byte)0)
            .U8(checked((byte)count));
        for (int i = 0; i < count; i++)
        {
            var entry = entries[i];
            writer.U32(entry.SkinId);
            if (entry.Keyword21.Length == EmoticonShortcutKeywordBytes)
            {
                writer.Raw(entry.Keyword21);
            }
            else
            {
                var padded = new byte[EmoticonShortcutKeywordBytes];
                int copy = Math.Min(entry.Keyword21.Length, EmoticonShortcutKeywordBytes);
                Array.Copy(entry.Keyword21, padded, copy);
                writer.Raw(padded);
            }
        }
        return writer.Bytes();
    }

    // ======================== C2139 / ACK2139 / N2434: Town Spray ========================

    public static Client110UseSprayRequest ReadUseSpray(ReadOnlySpan<byte> body)
    {
        if (body.Length != UseSprayRequestBytes)
            throw new ProtocolException($"110CN C2139 requires 22 bytes; actual={body.Length}");
        // Native 0x32b9c74..0x32b9ca0: posX at +0x0d (13), posY at +0x11 (17), facing at +0x15 (21).
        int posX = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13, 4));
        int posY = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17, 4));
        byte facing = body[21];
        return new Client110UseSprayRequest(posX, posY, facing);
    }

    public static byte[] UseSprayAccepted() => [1];

    public static byte[] UseSprayRejected(ushort errorCode = 3)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // Native N2434 (0x32ba2d0): I32(mode: 0/1 add, 2 remove) + I32(cnt) + cnt * 27B entry.
    public static byte[] SprayInAreaNotice(int mode, IReadOnlyList<Client110SprayAreaEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var writer = new PacketWriter(8 + entries.Count * SprayAreaEntryBytes)
            .I32(mode)
            .I32(entries.Count);
        foreach (var e in entries)
        {
            writer.U16(e.CharacterId)
                .U32(e.SkinId)
                .I32(e.TownId)
                .I32(e.AreaId)
                .I32(e.PosX)
                .I32(e.PosY)
                .U8(e.Facing)
                .U32(e.SpraySeqId);
        }
        return writer.Bytes();
    }

    // ======================== C254 / ACK254: Change Emotion ========================

    public static ushort ReadChangeEmotion(ReadOnlySpan<byte> body)
    {
        if (body.Length != ChangeEmotionRequestBytes)
            throw new ProtocolException($"110CN C254 requires 2 bytes; actual={body.Length}");
        return BinaryPrimitives.ReadUInt16LittleEndian(body);
    }

    public static byte[] ChangeEmotionAccepted(ushort emotionId)
        => new PacketWriter(3).U8(1).U16(emotionId).Bytes();

    public static byte[] ChangeEmotionRejected(ushort errorCode = 1)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();
}
