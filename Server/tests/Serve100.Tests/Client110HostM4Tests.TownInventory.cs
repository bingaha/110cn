using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110HostM4Tests
{
    private static LocalItemAsset TownExpiryItem(ushort slot, uint count)
    {
        byte[] core = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(56), 2_000_000_000u);
        return new(Guid.NewGuid(), MaterialTemplate, count, 0, slot,
            new(0, 0, ExpiresAt: 2_000_000_000), core.ToImmutableArray(), []);
    }

    private static async Task TownBagDeltaPreservesExpiryAndEntryFull()
    {
        await using var host = await HostHarness.CreateAsync();
        var unchanged = TownExpiryItem(121, 5);
        var changed = TownExpiryItem(122, 7);
        var removed = TownExpiryItem(123, 9);
        var added = TownExpiryItem(124, 2);
        var before = host.Session.Snapshot.Get<LocalAssetsSnapshot>()! with
        {
            Gold = 123, Items = [unchanged, changed, removed]
        };
        var after = before with
        {
            Gold = 456, Revision = before.Revision + 1,
            Items = [unchanged, changed with { Count = 8 }, added]
        };
        var frames = new List<WirePacket>();
        var context = new RouteContext(host.Session, (raw, _) =>
        {
            frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var returned = new LocalRevivalOutcome(LocalRevivalStatus.Returned, host.Account, after, LocalDungeonState.Empty);
        await Client110DungeonModule.ProjectRevivalAsync(returned, context, 7, 42, default, before);
        Check.True(frames.All(p => p.Opcode != 13), "Ordinary return must not use N13");
        var delta = frames.Single(p => p.Opcode == 14).Body;
        Check.Equal((byte)0, delta[0]);
        Check.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
        var rows = Enumerable.Range(0, 4).Select(i => delta.AsSpan(3 + i * Client110AssetsPackets.ItemRowBytes, Client110AssetsPackets.ItemRowBytes).ToArray())
            .ToDictionary(row => BinaryPrimitives.ReadUInt16LittleEndian(row));
        Check.True(rows.Keys.Order().SequenceEqual(new ushort[] { 0, 122, 123, 124 }), "Only wallet and changed/deleted slots belong in N14");
        Check.Equal(456u, BinaryPrimitives.ReadUInt32LittleEndian(rows[0].AsSpan(6)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(rows[123].AsSpan(2)));
        Check.Equal(2_000_000_000u, BinaryPrimitives.ReadUInt32LittleEndian(rows[122].AsSpan(56)));
        Check.Bytes(Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(added)), rows[124]);

        frames.Clear();
        await Client110DungeonModule.ProjectRevivalAsync(returned, context, 8, 42, default, after);
        Check.True(frames.All(p => p.Opcode is not (13 or 14)), "Unchanged repeat return sends no bag rows");

        frames.Clear();
        await Client110AssetsSkillsModule.ProjectBagAsync(context, 9, after, default);
        var initial = frames.Single(p => p.Opcode == 13 && p.Body[0] == 0).Body;
        Check.Bytes(Client110DungeonModule.BuildBagN13(after), initial);
        Check.Equal((ushort)5, BinaryPrimitives.ReadUInt16LittleEndian(initial.AsSpan(3)));

        // A failed projection never changes durable assets; reconnect replays full state.
        var failed = context with { SendAsync = (_, _) => throw new IOException("simulated disconnect") };
        bool threw = false;
        try { await Client110DungeonModule.ProjectRevivalAsync(returned, failed, 10, 42, default, before); }
        catch (IOException) { threw = true; }
        Check.True(threw);
        frames.Clear();
        await Client110AssetsSkillsModule.ProjectBagAsync(context, 11, after, default);
        Check.Bytes(initial, frames.Single(p => p.Opcode == 13 && p.Body[0] == 0).Body);
    }

    private static Task TownBagDeltaReplacesInstancesAndFencesBaselines()
    {
        var item = TownExpiryItem(121, 1);
        var before = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 42, 5, []) { Items = [item] };
        var after = before with { Revision = 6, Items = [item with { InstanceId = Guid.NewGuid() }] };
        var packets = Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(before, after);
        Check.Equal(2, packets.Length);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(packets[0].Body.AsSpan(5)));
        Check.Bytes(Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(after.Items[0])), packets[1].Body.AsSpan(3).ToArray());
        foreach (var invalid in new LocalAssetsSnapshot?[]
        {
            null, before with { Owner = Guid.NewGuid() }, before with { Epoch = 2 },
            before with { CharacterId = 43 }, before with { BagExpansion = 8 },
            before with { Revision = 7 }, before with { AccountRevision = 1 }
        })
        {
            var recovered = Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(invalid, after);
            Check.Equal(1, recovered.Length);
            Check.Equal((ushort)13, recovered[0].Opcode);
            Check.Bytes(Client110DungeonModule.BuildBagN13(after), recovered[0].Body);
        }
        return Task.CompletedTask;
    }
}
