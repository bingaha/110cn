using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110M3Tests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN C33 quest trigger 9B/10B, question answer 9B, and padding length helper", QuestTriggerAndQuestionC33);
        yield return ("110CN NOTI 561 active quests encodes three groups with trailing zero counts", ActiveQuestsNoti561);
        yield return ("110CN NOTI 342 cleared quests encodes sparse U32 IDs below 40000", ClearedQuestsNoti342);
        yield return ("110CN ACK 21 NPC buy encodes 206B with 188B item row and 153B auto-padding", NpcBuyAck21AndRow188);
        yield return ("110CN NPC repurchase loop NOTI 292, C310 5B, and ACK 310 3B", NpcRepurchaseFlow);
        yield return ("110CN C30 experience book 3B and ACK 410 level ticket 16B U64 experience", ExperienceBookC30AndLevelTicketAck410);
        yield return ("110CN ACK 160 box open encodes 19B U16 displayMode header and 11B reward rows", BoxOpenAck160);
        yield return ("110CN C494 class change scroll accepts 3B and 4B forms with padding length helper", ClassChangeScrollC494);
    }

    private static Task QuestTriggerAndQuestionC33()
    {
        Check.Equal((ushort)33, Client110QuestPackets.TriggerOpcode);
        Check.True(Client110QuestPackets.IsIncrementTrigger(0x10));
        Check.True(Client110QuestPackets.IsIncrementTrigger(0x20));
        Check.True(Client110QuestPackets.IsIncrementTrigger(0x40));
        Check.True(!Client110QuestPackets.IsIncrementTrigger(0x30));
        Check.True(!Client110QuestPackets.IsIncrementTrigger(0));
        Check.True(!Client110QuestPackets.IsIncrementTrigger(uint.MaxValue));

        // 9B ordinary trigger: trigger = 0
        byte[] ordinaryZero = new PacketWriter(9).U16(33).U16(3145).U32(0).U8(0).Bytes();
        var r0 = Client110QuestPackets.ReadTriggerRequest(ordinaryZero);
        Check.Equal((ushort)3145, r0.QuestId);
        Check.Equal(0u, r0.Trigger);
        Check.Equal((byte)0, r0.Increment);
        Check.True(!r0.HasIncrement);
        Check.True(!r0.HasExplicitTrigger);

        // 9B ordinary trigger: trigger = 0xFFFFFFFF (sentinel, no explicit trigger)
        byte[] ordinaryMax = new PacketWriter(9).U16(33).U16(3145).U32(uint.MaxValue).U8(0).Bytes();
        var rMax = Client110QuestPackets.ReadTriggerRequest(ordinaryMax);
        Check.Equal(uint.MaxValue, rMax.Trigger);
        Check.True(!rMax.HasIncrement);
        Check.True(!rMax.HasExplicitTrigger);

        // 9B explicit non-increment trigger: 0x30 is explicitly excluded by native ((t-0x10)&~0x30)==0 && t!=0x30
        byte[] ordinary30 = new PacketWriter(9).U16(33).U16(9001).U32(0x30).U8(0).Bytes();
        var r30 = Client110QuestPackets.ReadTriggerRequest(ordinary30);
        Check.Equal((ushort)9001, r30.QuestId);
        Check.Equal(0x30u, r30.Trigger);
        Check.True(!r30.HasIncrement);
        Check.True(r30.HasExplicitTrigger);

        // 10B increment triggers: 0x10, 0x20, 0x40
        foreach (uint trig in new uint[] { 0x10, 0x20, 0x40 })
        {
            byte[] incBytes = new PacketWriter(10).U16(33).U16(5432).U32(trig).U8(7).U8(0).Bytes();
            var ri = Client110QuestPackets.ReadTriggerRequest(incBytes);
            Check.Equal((ushort)5432, ri.QuestId);
            Check.Equal(trig, ri.Trigger);
            Check.Equal((byte)7, ri.Increment);
            Check.True(ri.HasIncrement);
            Check.True(ri.HasExplicitTrigger);

            // 16B Skipjack-padded 10B increment trigger (including increment == 0)
            Check.Equal(16, Client110PacketCrypto.PaddedLength(Client110QuestPackets.TriggerOpcode, 10));
            byte[] padded10 = new byte[16];
            new PacketWriter(10).U16(33).U16(5432).U32(trig).U8(0).U8(0).Bytes().CopyTo(padded10, 0);
            Check.Equal((int?)10, Client110QuestPackets.TryTriggerRequestLength(padded10));
        }

        // 9B question answer callback (0x3c5ef20): answer = 3 and answer = 0
        byte[] question3 = new PacketWriter(9).U16(33).U16(2200).U32(0).U8(3).Bytes();
        var qa3 = Client110QuestPackets.ReadQuestionAnswer(question3);
        Check.Equal((ushort)2200, qa3.Id);
        Check.Equal((byte)3, qa3.Answer);
        var qa0 = Client110QuestPackets.ReadQuestionAnswer(ordinaryZero);
        Check.Equal((ushort)3145, qa0.Id);
        Check.Equal((byte)0, qa0.Answer);

        // Padding length helper preserves 9B question answer (with non-zero body[8]) and 9B ordinary triggers
        Check.Equal(16, Client110PacketCrypto.PaddedLength(Client110QuestPackets.TriggerOpcode, 9));
        byte[] paddedQuestion = new byte[16];
        question3.CopyTo(paddedQuestion, 0);
        Check.Equal((int?)9, Client110QuestPackets.TryTriggerRequestLength(paddedQuestion));

        byte[] paddedOrdinaryMax = new byte[16];
        ordinaryMax.CopyTo(paddedOrdinaryMax, 0);
        Check.Equal((int?)9, Client110QuestPackets.TryTriggerRequestLength(paddedOrdinaryMax));

        // Rejections: malformed tail, legacy 6B/7B, mismatched trigger vs length, wrong opcode
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadTriggerRequest(question3));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadTriggerRequest(new byte[6] { 33, 0, 1, 0, 1, 0 }));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadTriggerRequest(new byte[7] { 33, 0, 1, 0, 0x10, 1, 0 }));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadTriggerRequest(new PacketWriter(9).U16(33).U16(1).U32(0x10).U8(0).Bytes()));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadTriggerRequest(new PacketWriter(10).U16(33).U16(1).U32(0).U8(1).U8(0).Bytes()));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadTriggerRequest(new PacketWriter(10).U16(33).U16(1).U32(0x10).U8(1).U8(1).Bytes()));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadQuestionAnswer(ordinaryMax));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadQuestionAnswer(new byte[6] { 33, 0, 1, 0, 0, 2 }));

        // TryTriggerRequestLength returns null on invalid headers/tails
        Check.Equal((int?)null, Client110QuestPackets.TryTriggerRequestLength(new byte[8]));
        Check.Equal((int?)null, Client110QuestPackets.TryTriggerRequestLength(new PacketWriter(9).U16(34).U16(1).U32(0).U8(0).Bytes()));
        Check.Equal((int?)null, Client110QuestPackets.TryTriggerRequestLength(new PacketWriter(9).U16(33).U16(1).U32(1).U8(2).Bytes()));
        Check.Equal((int?)null, Client110QuestPackets.TryTriggerRequestLength(new PacketWriter(10).U16(33).U16(1).U32(0x10).U8(1).U8(9).Bytes()));
        return Task.CompletedTask;
    }

    private static Task ActiveQuestsNoti561()
    {
        Check.Equal((ushort)561, Client110QuestPackets.ActiveQuestsOpcode);

        // Empty active list: 3 x U32(0) = 12B
        byte[] empty = Client110QuestPackets.ActiveQuests([]);
        Check.Bytes(new byte[12], empty);

        // Single-group overload orders by QuestId and appends U32(0) + U32(0)
        byte[] single = Client110QuestPackets.ActiveQuests([(3145, 1u), (120, 5u), (39999, 0u)]);
        Check.Equal(12 + 3 * 6, single.Length);
        var reader = new PacketReader(single);
        Check.Equal(3u, reader.U32());
        Check.Equal((ushort)120, reader.U16()); Check.Equal(5u, reader.U32());
        Check.Equal((ushort)3145, reader.U16()); Check.Equal(1u, reader.U32());
        Check.Equal((ushort)39999, reader.U16()); Check.Equal(0u, reader.U32());
        Check.Equal(0u, reader.U32()); // group 2 count
        Check.Equal(0u, reader.U32()); // group 3 count
        reader.End();

        // Three-group overload populates all three native lists
        byte[] triple = Client110QuestPackets.ActiveQuests(
            [(500, 2u)],
            [(1002, 10u), (1001, 4u)],
            [(20001, 3u)]);
        Check.Equal(12 + 4 * 6, triple.Length);
        var r3 = new PacketReader(triple);
        Check.Equal(1u, r3.U32());
        Check.Equal((ushort)500, r3.U16()); Check.Equal(2u, r3.U32());
        Check.Equal(2u, r3.U32());
        Check.Equal((ushort)1001, r3.U16()); Check.Equal(4u, r3.U32());
        Check.Equal((ushort)1002, r3.U16()); Check.Equal(10u, r3.U32());
        Check.Equal(1u, r3.U32());
        Check.Equal((ushort)20001, r3.U16()); Check.Equal(3u, r3.U32());
        r3.End();

        // Bounds & uniqueness rejections
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ActiveQuests([(0, 1u)]));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ActiveQuests([(40000, 1u)]));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ActiveQuests([(3145, 1u), (3145, 2u)]));
        return Task.CompletedTask;
    }

    private static Task ClearedQuestsNoti342()
    {
        Check.Equal((ushort)342, Client110QuestPackets.ClearedQuestsOpcode);
        Check.Equal(40000, Client110QuestPackets.MaxClearedQuestId);

        // Empty list: U32(0) = 4B
        Check.Bytes([0, 0, 0, 0], Client110QuestPackets.ClearedQuests([]));

        // Sparse list sorted ascending, supporting IDs >= 30000 and < 40000
        byte[] sparse = Client110QuestPackets.ClearedQuests([39999u, 3145u, 35000u, 1u]);
        Check.Equal(4 + 4 * 4, sparse.Length);
        var reader = new PacketReader(sparse);
        Check.Equal(4u, reader.U32());
        Check.Equal(1u, reader.U32());
        Check.Equal(3145u, reader.U32());
        Check.Equal(35000u, reader.U32());
        Check.Equal(39999u, reader.U32());
        reader.End();

        // Bounds & duplicate rejections
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ClearedQuests([0u]));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ClearedQuests([40000u]));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ClearedQuests([40001u]));
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ClearedQuests([3145u, 3145u]));
        return Task.CompletedTask;
    }

    private static Task NpcBuyAck21AndRow188()
    {
        Check.Equal((ushort)21, Client110CommercePackets.BuyOpcode);
        Check.Equal(153, Client110CommercePackets.ItemRow100Bytes);
        Check.Equal(188, Client110CommercePackets.ItemRow110Bytes);
        Check.Equal(206, Client110CommercePackets.BuyAcceptedFixedBytes);

        // Build a 153B row with distinct markers across native offsets
        byte[] row153 = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(row153.AsSpan(0), 65);
        BinaryPrimitives.WriteUInt32LittleEndian(row153.AsSpan(2), 2600001u);
        BinaryPrimitives.WriteUInt32LittleEndian(row153.AsSpan(6), 10u);
        row153[0x0A] = 12; // reinforcement
        row153[0x57] = 8;  // forge
        row153[0x7B] = 4;  // fusion flag
        row153[0x90] = 1; row153[0x91] = 2; row153[0x92] = 3; row153[0x93] = 4;
        row153[152] = 0xAB;

        byte[] ackFrom153 = Client110CommercePackets.BuyAccepted(123456u, 77u, 0u, 888u, row153);
        Check.Equal(206, ackFrom153.Length);
        Check.Equal((byte)1, ackFrom153[0]);
        Check.Equal(123456u, BinaryPrimitives.ReadUInt32LittleEndian(ackFrom153.AsSpan(1)));
        Check.Equal(77u, BinaryPrimitives.ReadUInt32LittleEndian(ackFrom153.AsSpan(5)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(ackFrom153.AsSpan(9)));
        Check.Equal(888u, BinaryPrimitives.ReadUInt32LittleEndian(ackFrom153.AsSpan(13)));
        Check.True(ackFrom153.AsSpan(17, 153).SequenceEqual(row153), "first 153B of ACK 21 item must match");
        Check.True(ackFrom153.AsSpan(17 + 153, Client110AssetsPackets.ItemRowBytes - 153).IndexOfAnyExcept((byte)0) < 0, "trailing 35B of padded item must be zero");
        Check.Equal((byte)0, ackFrom153[205]);

        // Gold above signed int32 clamps via LocalCommercePackets.GoldView
        byte[] ackClampedGold = Client110CommercePackets.BuyAccepted(uint.MaxValue, 1u, 2u, 3u, row153);
        Check.Equal((uint)int.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(ackClampedGold.AsSpan(1)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(ackClampedGold.AsSpan(5)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(ackClampedGold.AsSpan(9)));
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(ackClampedGold.AsSpan(13)));

        // Explicit 188B row preserves tail bytes [153..187]
        byte[] row188 = Client110CommercePackets.ToItemRow188(row153);
        Check.Equal(188, row188.Length);
        row188[153] = 0x55;
        row188[187] = 0xEE;
        byte[] ackFrom188 = Client110CommercePackets.BuyAccepted(500u, 10u, 20u, 30u, row188);
        Check.Equal(206, ackFrom188.Length);
        Check.True(ackFrom188.AsSpan(17, 188).SequenceEqual(row188), "188B row must be written verbatim");
        Check.Equal((byte)0, ackFrom188[205]);

        // LocalCommerceItemView convenience overload matches NativeRow + 35B zero pad
        var view = new LocalCommerceItemView(65, 2600001u, 5u, 35, new byte[119]);
        byte[] ackView = Client110CommercePackets.BuyAccepted(999u, 11u, 22u, view);
        Check.Equal(206, ackView.Length);
        Check.True(ackView.AsSpan(17, 153).SequenceEqual(LocalEquipmentSelectionPackets.NativeRow(view)));
        Check.True(ackView.AsSpan(170, 35).IndexOfAnyExcept((byte)0) < 0);

        // Optional tail rows (10B each: U32 template + U32 count + U16 slot)
        byte[] ackWithTail = Client110CommercePackets.BuyAccepted(100u, 0u, 0u, 0u, row153, [(3033u, 25u, 121)]);
        Check.Equal(216, ackWithTail.Length);
        Check.Equal((byte)1, ackWithTail[205]);
        Check.Equal(3033u, BinaryPrimitives.ReadUInt32LittleEndian(ackWithTail.AsSpan(206)));
        Check.Equal(25u, BinaryPrimitives.ReadUInt32LittleEndian(ackWithTail.AsSpan(210)));
        Check.Equal((ushort)121, BinaryPrimitives.ReadUInt16LittleEndian(ackWithTail.AsSpan(214)));

        // Failure ACK 21 = 3B
        Check.Bytes([0, 4, 0], Client110CommercePackets.BuyRejected());
        Check.Bytes([0, 7, 0], Client110CommercePackets.BuyRejected(7));

        // Invalid row lengths rejected
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ToItemRow188(new byte[119]));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.BuyAccepted(1u, 0u, 0u, 0u, new byte[152]));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.BuyAccepted(1u, 0u, 0u, 0u, new byte[189]));
        return Task.CompletedTask;
    }

    private static Task NpcRepurchaseFlow()
    {
        Check.Equal((ushort)292, Client110CommercePackets.RepurchaseListOpcode);
        Check.Equal((ushort)310, Client110CommercePackets.RepurchaseOpcode);

        // NOTI 292 empty list = 1B [0x00]
        Check.Bytes([0], Client110CommercePackets.RepurchaseList([]));

        // NOTI 292 with two entries: one 188B and one 153B (auto-padded to 188B)
        byte[] rowA = new byte[188];
        BinaryPrimitives.WriteUInt16LittleEndian(rowA.AsSpan(0), 9);
        BinaryPrimitives.WriteUInt32LittleEndian(rowA.AsSpan(2), 10001u);
        rowA[187] = 0x7A;

        byte[] rowB153 = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(rowB153.AsSpan(0), 10);
        BinaryPrimitives.WriteUInt32LittleEndian(rowB153.AsSpan(2), 10002u);
        rowB153[152] = 0x3C;

        byte[] listBody = Client110CommercePackets.RepurchaseList([(4500u, rowA), (9800u, rowB153)]);
        Check.Equal(1 + 2 * 192, listBody.Length);
        Check.Equal((byte)2, listBody[0]);
        Check.Equal(4500u, BinaryPrimitives.ReadUInt32LittleEndian(listBody.AsSpan(1)));
        Check.True(listBody.AsSpan(5, 188).SequenceEqual(rowA));
        Check.Equal(9800u, BinaryPrimitives.ReadUInt32LittleEndian(listBody.AsSpan(193)));
        Check.True(listBody.AsSpan(197, 153).SequenceEqual(rowB153));
        Check.True(listBody.AsSpan(197 + 153, Client110AssetsPackets.ItemRowBytes - 153).IndexOfAnyExcept((byte)0) < 0);

        // NOTI 292 rejections
        Check.Throws<ProtocolException>(() => Client110CommercePackets.RepurchaseList([(100u, new byte[100])]));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.RepurchaseList([(100u, null!)]));

        // C310 5B request: U8(index) + U32(npcId)
        byte[] c310 = new PacketWriter(5).U8(2).U32(0x00001234u).Bytes();
        var req = Client110CommercePackets.ReadRepurchaseRequest(c310);
        Check.Equal((byte)2, req.Index);
        Check.Equal(0x00001234u, req.NpcId);
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadRepurchaseRequest(new byte[4]));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadRepurchaseRequest(new byte[6]));

        // ACK 310 3B success / failure
        Check.Bytes([1, 0x45, 0x00], Client110CommercePackets.RepurchaseAccepted(0x0045));
        Check.Bytes([0, 0x00, 0x00], Client110CommercePackets.RepurchaseRejected());
        Check.Bytes([0, 0x46, 0x00], Client110CommercePackets.RepurchaseRejected(0x46));
        return Task.CompletedTask;
    }

    private static Task ExperienceBookC30AndLevelTicketAck410()
    {
        Check.Equal((ushort)30, Client110CommercePackets.ExperienceBookOpcode);
        Check.Equal((ushort)410, Client110CommercePackets.LevelTicketOpcode);

        // C30 3B: U16(slot) + U8(countOrFlag)
        byte[] c30 = new PacketWriter(3).U16(71).U8(1).Bytes();
        var book = Client110CommercePackets.ReadExperienceBook(c30);
        Check.Equal((ushort)71, book.Slot);
        Check.Equal((byte)1, book.CountOrFlag);

        var bookMulti = Client110CommercePackets.ReadExperienceBook(new PacketWriter(3).U16(88).U8(5).Bytes());
        Check.Equal((ushort)88, bookMulti.Slot);
        Check.Equal((byte)5, bookMulti.CountOrFlag);

        // Reject legacy 2B and malformed 4B
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadExperienceBook(new byte[2] { 71, 0 }));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadExperienceBook(new byte[4]));

        // ACK 410 16B: U8(1) + U16(slot) + U8(list) + U64(expDelta) + U16(sp) + U16(tp)
        const ulong exp64 = 0x0000_0005_1234_5678UL; // > uint.MaxValue to verify U64 encoding
        byte[] ack410 = Client110CommercePackets.LevelTicketAccepted(72, 0, exp64, 150, 4);
        Check.Equal(16, ack410.Length);
        Check.Equal((byte)1, ack410[0]);
        Check.Equal((ushort)72, BinaryPrimitives.ReadUInt16LittleEndian(ack410.AsSpan(1)));
        Check.Equal((byte)0, ack410[3]);
        Check.Equal(exp64, BinaryPrimitives.ReadUInt64LittleEndian(ack410.AsSpan(4)));
        Check.Equal((ushort)150, BinaryPrimitives.ReadUInt16LittleEndian(ack410.AsSpan(12)));
        Check.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(ack410.AsSpan(14)));

        // LocalLevelTicketRequest convenience overload matches byte-for-byte
        byte[] ack410Req = Client110CommercePackets.LevelTicketAccepted(new LocalLevelTicketRequest(72, 0), exp64, 150, 4);
        Check.Bytes(ack410, ack410Req);

        // Failure ACK 410 = 3B
        Check.Bytes([0, 0, 0], Client110CommercePackets.LevelTicketRejected());
        Check.Bytes([0, 3, 0], Client110CommercePackets.LevelTicketRejected(3));
        return Task.CompletedTask;
    }

    private static Task BoxOpenAck160()
    {
        Check.Equal((ushort)160, Client110CommercePackets.BoxOpenOpcode);
        Check.Equal(19, Client110CommercePackets.BoxOpenHeaderBytes);
        Check.Equal(11, Client110CommercePackets.BoxOpenRewardBytes);

        // 0-reward box (e.g. cargo stage gift): exact 19B header with U16 displayMode
        byte[] emptyBox = Client110CommercePackets.BoxOpenAccepted(490709682u, 65, []);
        Check.Equal(19, emptyBox.Length);
        var rEmpty = new PacketReader(emptyBox);
        Check.Equal((byte)1, rEmpty.U8());
        Check.Equal((ushort)0, rEmpty.U16()); // U16 displayMode
        Check.Equal(490709682u, rEmpty.U32());
        Check.Equal((ushort)65, rEmpty.U16());
        Check.Equal(1u, rEmpty.U32());
        Check.Equal(0u, rEmpty.U32());
        Check.Equal((ushort)0, rEmpty.U16());
        rEmpty.End();

        // 2-reward box with custom U16 displayMode and Extra byte: 19 + 2 * 11 = 41B
        byte[] multiBox = Client110CommercePackets.BoxOpenAccepted(
            1000500u,
            70,
            [
                new Client110BoxReward(2600001u, 10u, AttachType: 2, Extra: 0),
                new Client110BoxReward(2600002u, 1u, AttachType: 0, Extra: 1)
            ],
            openedCount: 3,
            displayMode: 0x0102);
        Check.Equal(41, multiBox.Length);
        var rMulti = new PacketReader(multiBox);
        Check.Equal((byte)1, rMulti.U8());
        Check.Equal((ushort)0x0102, rMulti.U16());
        Check.Equal(1000500u, rMulti.U32());
        Check.Equal((ushort)70, rMulti.U16());
        Check.Equal(3u, rMulti.U32());
        Check.Equal(0u, rMulti.U32());
        Check.Equal((ushort)2, rMulti.U16());
        // Reward 0 (11B)
        Check.Equal(2600001u, rMulti.U32());
        Check.Equal(10u, rMulti.U32());
        Check.Equal((byte)0, rMulti.U8());
        Check.Equal((byte)2, rMulti.U8());
        Check.Equal((byte)0, rMulti.U8());
        // Reward 1 (11B)
        Check.Equal(2600002u, rMulti.U32());
        Check.Equal(1u, rMulti.U32());
        Check.Equal((byte)0, rMulti.U8());
        Check.Equal((byte)0, rMulti.U8());
        Check.Equal((byte)1, rMulti.U8());
        rMulti.End();

        // SelectionBoxOpened adapter from 100-cap LocalSelectionBoxReward
        byte[] selection = Client110CommercePackets.SelectionBoxOpened(
            1000600u,
            66,
            [new LocalSelectionBoxReward(3033u, 50u, 1)]);
        Check.Equal(19 + 11, selection.Length);
        Check.Equal((byte)1, selection[0]);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(selection.AsSpan(1)));
        Check.Equal(3033u, BinaryPrimitives.ReadUInt32LittleEndian(selection.AsSpan(19)));
        Check.Equal(50u, BinaryPrimitives.ReadUInt32LittleEndian(selection.AsSpan(23)));
        Check.Equal((byte)0, selection[27]);
        Check.Equal((byte)1, selection[28]);
        Check.Equal((byte)0, selection[29]);

        // Failure & validation
        Check.Bytes([0, 0, 0], Client110CommercePackets.BoxOpenRejected());
        Check.Bytes([0, 11, 0], Client110CommercePackets.BoxOpenRejected(11));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.BoxOpenAccepted(0u, 65, []));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.BoxOpenAccepted(uint.MaxValue, 65, []));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.BoxOpenAccepted(100u, 65, [], openedCount: 0));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.SelectionBoxOpened(100u, 65, []));
        return Task.CompletedTask;
    }

    private static Task ClassChangeScrollC494()
    {
        Check.Equal((ushort)494, Client110CommercePackets.ClassChangeScrollOpcode);

        // 3B form (0x2aad13e / 0x4590e97): U16(slot) + U8(grow), implicit mode = 0
        byte[] form3 = new PacketWriter(3).U16(66).U8(3).Bytes();
        var req3 = Client110CommercePackets.ReadClassChangeScroll(form3);
        Check.Equal((ushort)66, req3.Slot);
        Check.Equal((byte)3, req3.Grow);
        Check.Equal((byte)0, req3.Mode);
        Check.True(!req3.HasExplicitMode);
        Check.Equal((int?)3, Client110CommercePackets.TryClassChangeScrollLength(form3));

        // 4B form (0x2d532d1 / 0x2d55d6b): mode = 0 and mode = 1
        byte[] form4Mode0 = new PacketWriter(4).U16(66).U8(3).U8(0).Bytes();
        var req4Mode0 = Client110CommercePackets.ReadClassChangeScroll(form4Mode0);
        Check.Equal((ushort)66, req4Mode0.Slot);
        Check.Equal((byte)3, req4Mode0.Grow);
        Check.Equal((byte)0, req4Mode0.Mode);
        Check.True(req4Mode0.HasExplicitMode);
        Check.Equal((int?)4, Client110CommercePackets.TryClassChangeScrollLength(form4Mode0));

        byte[] form4Mode1 = new PacketWriter(4).U16(67).U8(4).U8(1).Bytes();
        var req4Mode1 = Client110CommercePackets.ReadClassChangeScroll(form4Mode1);
        Check.Equal((ushort)67, req4Mode1.Slot);
        Check.Equal((byte)4, req4Mode1.Grow);
        Check.Equal((byte)1, req4Mode1.Mode);
        Check.True(req4Mode1.HasExplicitMode);
        Check.Equal((int?)4, Client110CommercePackets.TryClassChangeScrollLength(form4Mode1));

        // 16B AES-padded bodies trim cleanly to 4B, staying compatible with both 110CN and 100-cap ReadTicket
        Check.Equal(16, Client110PacketCrypto.PaddedLength(Client110CommercePackets.ClassChangeScrollOpcode, 3));
        Check.Equal(16, Client110PacketCrypto.PaddedLength(Client110CommercePackets.ClassChangeScrollOpcode, 4));

        byte[] padded3 = new byte[16];
        form3.CopyTo(padded3, 0);
        int? lenPadded3 = Client110CommercePackets.TryClassChangeScrollLength(padded3);
        Check.Equal((int?)4, lenPadded3);
        int trimmedLen3 = lenPadded3 ?? 0;
        var trimmed3 = Client110CommercePackets.ReadClassChangeScroll(padded3.AsSpan(0, trimmedLen3));
        Check.Equal((ushort)66, trimmed3.Slot);
        Check.Equal((byte)3, trimmed3.Grow);
        Check.Equal((byte)0, trimmed3.Mode);
        var legacy3 = LocalClassChangePackets.ReadTicket(padded3.AsSpan(0, trimmedLen3));
        Check.Equal((ushort)66, legacy3.Slot);
        Check.Equal((byte)3, legacy3.Grow);
        Check.Equal((byte)0, legacy3.Mode);

        byte[] padded4Mode1 = new byte[16];
        form4Mode1.CopyTo(padded4Mode1, 0);
        int? lenPadded4 = Client110CommercePackets.TryClassChangeScrollLength(padded4Mode1);
        Check.Equal((int?)4, lenPadded4);
        int trimmedLen4 = lenPadded4 ?? 0;
        var trimmed4 = Client110CommercePackets.ReadClassChangeScroll(padded4Mode1.AsSpan(0, trimmedLen4));
        Check.Equal((ushort)67, trimmed4.Slot);
        Check.Equal((byte)4, trimmed4.Grow);
        Check.Equal((byte)1, trimmed4.Mode);

        // Reject invalid lengths
        Check.Equal((int?)null, Client110CommercePackets.TryClassChangeScrollLength(new byte[2]));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadClassChangeScroll(new byte[2]));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadClassChangeScroll(new byte[5]));
        Check.Throws<ProtocolException>(() => Client110CommercePackets.ReadClassChangeScroll(padded3));
        return Task.CompletedTask;
    }
}
