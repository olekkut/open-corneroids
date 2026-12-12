using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Multiplayer;
using OpenCorneroids.Simulation.Navigation;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Tests.Multiplayer;

public sealed class WorldSnapshotChunkerTests
{
    internal static WorldSnapshot CreateRichWorldSnapshot()
    {
        const int size = 8;
        var cells = new ushort[size * size * size];
        cells[WorldSnapshot.CellIndex(size, 1, 2, 3)] = 1;
        cells[WorldSnapshot.CellIndex(size, 2, 2, 3)] = 2;

        const int shipSize = 4;
        var shipCells = new ushort[shipSize * shipSize * shipSize];
        shipCells[WorldSnapshot.CellIndex(shipSize, 1, 1, 1)] = 1;

        var ship = new ShipSnapshot(
            Position: new Vector3(12f, -4f, 8f),
            Rotation: Quaternion.Identity,
            LinearVelocity: new Vector3(0.5f, 0f, -0.25f),
            AngularVelocity: Vector3.Zero,
            Size: shipSize,
            Palette: [WorldSnapshot.AirBlockId, 10],
            Cells: shipCells)
        {
            Name = "Scout Mk1",
            Objects = [new PlacedObject(20, new Int3(0, 0, 0), 0, 0f)],
            Turned = [new TurnedCell(new Int3(1, 1, 1), 5)],
            Consoles = [new SavedConsole(new Int3(1, 1, 1), [new SavedConsoleGroup(0, "W", [new Int3(0, 0, 0)])])],
            Containers = [new SavedContainer(new Int3(2, 1, 1), [new ItemStack(10, 4), null, new ItemStack(11, 2)])],
        };

        return new WorldSnapshot(
            Name: "Orbital Station",
            SavedAt: new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero),
            Itemset: new ItemsetBinding("default", "Vanilla", "vanilla", "sha256:test-world-hash"),
            Seed: 42,
            Size: size,
            Palette: [WorldSnapshot.AirBlockId, 10, 15],
            Cells: cells,
            Player: new PlayerState(new Vector3(4f, 4f, 4f), Vector3.Zero, 0.1f, 0.2f),
            Inventory: [new ItemStack(10, 16), null])
        {
            Objects = [new PlacedObject(30, new Int3(3, 3, 3), 2, 0.5f)],
            Turned = [new TurnedCell(new Int3(2, 2, 3), 7)],
            Consoles = [new SavedConsole(new Int3(2, 2, 3), [new SavedConsoleGroup(1, "Space", [new Int3(1, 2, 3)])])],
            Containers = [new SavedContainer(new Int3(1, 2, 3), [new ItemStack(15, 9), null, null])],
            Beacons = [new Beacon(new Vector3(10f, 20f, 30f), "Home Base")],
            Ships = [ship],
            Suit = new SuitState(95.0, 80.0, [null, null], []),
            Rules = new Dictionary<string, string>(StringComparer.Ordinal) { ["sv_mine_reach"] = "5" },
        };
    }

    [Fact]
    public void ChunkAndReassemble_PreservesCompleteWorldSnapshot_IncludingOutOfOrderAndDuplicateChunks()
    {
        var original = CreateRichWorldSnapshot();
        var transfer = WorldSnapshotChunker.CreateTransfer(transferId: 7, original, chunkSizeBytes: 64);

        Assert.True(transfer.Chunks.Count > 5);
        Assert.All(transfer.Chunks, c => Assert.True(c.Data.Length <= 64));

        // Round-trip Begin/Chunk/End wire codecs and deliver chunks in reversed order + a duplicate
        var assembler = new WorldSnapshotAssembler();
        var beginPacket = transfer.Begin.Encode();
        NetProtocol.DecodeHeader(beginPacket.AsMemory(), out var beginPayload);
        assembler.Begin(SnapshotBeginMessage.Read(new NetBinaryReader(beginPayload)));
        Assert.True(assembler.InProgress);

        for (int i = transfer.Chunks.Count - 1; i >= 0; i--)
        {
            byte[] chunkPacket = transfer.Chunks[i].Encode();
            NetProtocol.DecodeHeader(chunkPacket.AsMemory(), out var chunkPayload);
            var decodedChunk = SnapshotChunkMessage.Read(new NetBinaryReader(chunkPayload));
            assembler.AddChunk(decodedChunk);
        }

        // Identical duplicate chunk must be accepted idempotently
        assembler.AddChunk(transfer.Chunks[0]);
        Assert.Equal(1.0f, assembler.Progress);

        byte[] endPacket = transfer.End.Encode();
        NetProtocol.DecodeHeader(endPacket.AsMemory(), out var endPayload);
        var restored = assembler.Complete(SnapshotEndMessage.Read(new NetBinaryReader(endPayload)));

        Assert.False(assembler.InProgress);
        Assert.Equal(original.Name, restored.Name);
        Assert.Equal(original.Seed, restored.Seed);
        Assert.Equal(original.Size, restored.Size);
        Assert.Equal(original.Palette, restored.Palette);
        Assert.Equal(original.Cells, restored.Cells);
        Assert.Equal(original.Objects, restored.Objects);
        Assert.Equal(original.Turned, restored.Turned);
        Assert.Equal(original.Beacons, restored.Beacons);
        Assert.Single(restored.Containers);
        Assert.Equal(original.Containers[0].Slots, restored.Containers[0].Slots);
        Assert.Single(restored.Ships);
        Assert.Equal("Scout Mk1", restored.Ships[0].Name);
        Assert.Equal(original.Ships[0].Cells, restored.Ships[0].Cells);
        Assert.Equal(original.Ships[0].Turned, restored.Ships[0].Turned);
        Assert.Equal(original.Ships[0].Containers[0].Slots, restored.Ships[0].Containers[0].Slots);
        Assert.Equal("5", restored.Rules["sv_mine_reach"]);
    }

    [Fact]
    public void Assembler_RejectsCorruptCrcTruncatedConflictingAndOversizedTransfers()
    {
        var world = CreateRichWorldSnapshot();
        var transfer = WorldSnapshotChunker.CreateTransfer(1, world, chunkSizeBytes: 128);

        // 1. Corrupted byte in chunk -> CRC32 mismatch
        {
            var assembler = new WorldSnapshotAssembler();
            assembler.Begin(transfer.Begin);
            for (int i = 0; i < transfer.Chunks.Count; i++)
            {
                var c = transfer.Chunks[i];
                if (i == 0)
                {
                    byte[] mutated = (byte[])c.Data.Clone();
                    mutated[0] ^= 0xFF;
                    assembler.AddChunk(new SnapshotChunkMessage(c.TransferId, c.ChunkIndex, mutated));
                }
                else
                {
                    assembler.AddChunk(c);
                }
            }
            Assert.Throws<NetProtocolException>(() => assembler.Complete(transfer.End));
            Assert.False(assembler.InProgress);
        }

        // 2. Missing chunk -> incomplete transfer
        {
            var assembler = new WorldSnapshotAssembler();
            assembler.Begin(transfer.Begin);
            for (int i = 0; i < transfer.Chunks.Count - 1; i++)
                assembler.AddChunk(transfer.Chunks[i]);
            Assert.Throws<NetProtocolException>(() => assembler.Complete(transfer.End));
        }

        // 3. Conflicting duplicate chunk
        {
            var assembler = new WorldSnapshotAssembler();
            assembler.Begin(transfer.Begin);
            assembler.AddChunk(transfer.Chunks[0]);
            byte[] different = (byte[])transfer.Chunks[0].Data.Clone();
            different[0] ^= 0x01;
            Assert.Throws<NetProtocolException>(() =>
                assembler.AddChunk(new SnapshotChunkMessage(transfer.Chunks[0].TransferId, 0, different)));
        }

        // 4. Oversized totalBytes rejected against assembler cap without huge allocation
        {
            var smallCapAssembler = new WorldSnapshotAssembler(maxSnapshotBytes: 256);
            Assert.Throws<NetProtocolException>(() =>
                smallCapAssembler.Begin(new SnapshotBeginMessage(1, TotalBytes: 512, ChunkCount: 1, Crc32: 0)));
        }

        // 5. Mismatched End CRC rejected
        {
            var assembler = new WorldSnapshotAssembler();
            assembler.Begin(transfer.Begin);
            foreach (var c in transfer.Chunks)
                assembler.AddChunk(c);
            Assert.Throws<NetProtocolException>(() =>
                assembler.Complete(new SnapshotEndMessage(transfer.End.TransferId, transfer.End.Crc32 ^ 1u)));
        }

        // 6. Valid transport CRC over corrupt .ocworld bytes throws NetProtocolException
        {
            byte[] garbageWorld = "NOT_AN_OCWS_FILE_AT_ALL"u8.ToArray();
            var badTransfer = WorldSnapshotChunker.CreateTransferFromBytes(9, garbageWorld, chunkSizeBytes: 16);
            var assembler = new WorldSnapshotAssembler();
            assembler.Begin(badTransfer.Begin);
            foreach (var c in badTransfer.Chunks)
                assembler.AddChunk(c);
            Assert.Throws<NetProtocolException>(() => assembler.Complete(badTransfer.End));
        }
    }

    [Fact]
    public void CvarSync_AppliesAndLocksServerRulesOnClient_AndPropagatesLiveServerChanges()
    {
        var world = CreateRichWorldSnapshot();
        var serverCvars = new CvarStore();
        serverCvars.Set(Cvars.MineReach, 6.0);
        serverCvars.Set(Cvars.PlayerSpeed, 9.0);

        var clientCvars = new CvarStore();
        clientCvars.SetString(Cvars.PlayerName, "Explorer");
        clientCvars.Set(Cvars.Interp, 0.15);

        var hub = new InMemoryNetHub();
        using var serverSession = new ServerSession(hub.Server, world.Itemset.Fingerprint);
        using var worldServer = new WorldSyncServer(serverSession, world, serverCvars);
        serverSession.Start(NetProtocol.DefaultPort);

        using var clientSession = new ClientSession(hub.CreateClient(), world.Itemset.Fingerprint, "Explorer");
        using var worldClient = new WorldSyncClient(clientSession, clientCvars);
        clientSession.Connect("127.0.0.1", NetProtocol.DefaultPort);

        for (int i = 0; i < 8; i++)
        {
            serverSession.Poll();
            clientSession.Poll();
        }

        Assert.True(worldClient.HasSnapshot);
        Assert.True(clientCvars.ServerRulesLocked);
        Assert.Equal(6.0, clientCvars.Get(Cvars.MineReach));
        Assert.Equal(9.0, clientCvars.Get(Cvars.PlayerSpeed));

        // Client cannot locally alter sv_ cvars while connected, but cl_ preferences stay writable
        Assert.False(clientCvars.TrySet(Cvars.MineReach, 3.0, out var lockError));
        Assert.Equal(CvarStore.ServerRulesLockedError, lockError);
        Assert.True(clientCvars.TrySet(Cvars.Interp, 0.2, out _));
        Assert.Equal(0.2, worldClient.Interpolator.InterpolationDelaySeconds, precision: 6);

        // Live server cvar change propagates to connected client automatically
        serverCvars.Set(Cvars.MineReach, 12.0);
        for (int i = 0; i < 4; i++)
        {
            serverSession.Poll();
            clientSession.Poll();
        }
        Assert.Equal(12.0, clientCvars.Get(Cvars.MineReach));

        // Disconnect unlocks sv_ rules on the client
        clientSession.Disconnect("Done");
        Assert.False(clientCvars.ServerRulesLocked);
        Assert.True(clientCvars.TrySet(Cvars.MineReach, 3.0, out _));
    }
}
