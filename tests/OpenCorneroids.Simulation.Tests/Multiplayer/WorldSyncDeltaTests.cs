using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Creatures;
using OpenCorneroids.Simulation.Multiplayer;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Tests.Multiplayer;

public sealed class WorldSyncDeltaTests
{
    static void PumpAll(ServerSession server, params ClientSession[] clients)
    {
        for (int round = 0; round < 8; round++)
        {
            server.Poll();
            foreach (var c in clients)
                c.Poll();
        }
    }

    [Fact]
    public void AllDeltaMessages_RoundTripThroughWireCodec()
    {
        var place = new BlockPlaceRequestMessage(1, new Int3(2, 3, 4), 17, 11);
        Assert.Equal(place, Decode(place.Encode(), MessageType.BlockPlaceRequest, BlockPlaceRequestMessage.Read));

        var remove = new BlockRemoveRequestMessage(0, new Int3(1, 2, 3));
        Assert.Equal(remove, Decode(remove.Encode(), MessageType.BlockRemoveRequest, BlockRemoveRequestMessage.Read));

        var delta = new BlockDeltaMessage(0, new Int3(1, 2, 3), WorldSnapshot.AirBlockId, 0, 2, 55);
        Assert.Equal(delta, Decode(delta.Encode(), MessageType.BlockDelta, BlockDeltaMessage.Read));

        var ship = new ShipMotionMessage(
            1, new Vector3(1, 2, 3), Quaternion.Identity, new Vector3(4, 5, 6), new Vector3(0.1f, 0.2f, 0.3f), 99);
        Assert.Equal(ship, Decode(ship.Encode(), MessageType.ShipMotion, ShipMotionMessage.Read));

        var input = new PlayerInputMessage(
            12, new Vector3(3, 4, 5), Quaternion.Identity, new Vector3(1, 0, 0), PlayerNetFlags.Boosting | PlayerNetFlags.Flashlight, 1);
        Assert.Equal(input, Decode(input.Encode(), MessageType.PlayerInput, PlayerInputMessage.Read));

        var batch = new PlayerStateBatchMessage(77, [
            new PlayerNetState(1, 12, new Vector3(3, 4, 5), Quaternion.Identity, Vector3.UnitX, 85f, 60f, PlayerNetFlags.Boosting, 1),
        ]);
        var batchOut = Decode(batch.Encode(), MessageType.PlayerStateBatch, PlayerStateBatchMessage.Read);
        Assert.Equal(batch.ServerTick, batchOut.ServerTick);
        Assert.Equal(batch.Players, batchOut.Players);

        var items = new FloatingItemSyncMessage(80, [
            new FloatingItemEntry(5, FloatingItemAction.Spawn, 10, 3, new Vector3(1, 2, 3), new Vector3(0, 1, 0), 0),
            new FloatingItemEntry(5, FloatingItemAction.Pickup, 10, 3, new Vector3(1, 2, 3), Vector3.Zero, 2),
        ]);
        var itemsOut = Decode(items.Encode(), MessageType.FloatingItemSync, FloatingItemSyncMessage.Read);
        Assert.Equal(items.Entries, itemsOut.Entries);

        var pSpawn = new ProjectileSpawnMessage(9, 1, 3, Vector3.One, Vector3.UnitZ * 40f, 25f, 81);
        Assert.Equal(pSpawn, Decode(pSpawn.Encode(), MessageType.ProjectileSpawn, ProjectileSpawnMessage.Read));

        var pHit = new ProjectileHitMessage(9, new Vector3(1, 1, 20), 0, new Int3(1, 1, 20), true, 0, 0, 25f, 82);
        Assert.Equal(pHit, Decode(pHit.Encode(), MessageType.ProjectileHit, ProjectileHitMessage.Read));

        var creatures = new CreatureSyncMessage(83, [
            new CreatureNetState(101, CreatureKind.Scavenger, NetWorldIds.FreeSpaceGridId, new Vector3(10, 0, 0), Vector3.UnitX, 50f, CreatureNetFlags.Alert),
            new CreatureNetState(102, CreatureKind.SwarmEgg, 0, new Vector3(2, 2, 2), Vector3.UnitY, 0f, CreatureNetFlags.Removed),
        ]);
        var creaturesOut = Decode(creatures.Encode(), MessageType.CreatureSync, CreatureSyncMessage.Read);
        Assert.Equal(creatures.Creatures, creaturesOut.Creatures);

        var dmg = new PlayerDamageMessage(2, 1, 30f, 22.5f, 77.5f, new Vector3(0, 0, -2f), "Laser");
        Assert.Equal(dmg, Decode(dmg.Encode(), MessageType.PlayerDamage, PlayerDamageMessage.Read));

        var death = new PlayerDeathMessage(2, 1, new Vector3(5, 6, 7), "Laser");
        Assert.Equal(death, Decode(death.Encode(), MessageType.PlayerDeath, PlayerDeathMessage.Read));

        var respawn = new PlayerRespawnMessage(2, new Vector3(70, 0, 0), Quaternion.Identity, 100f, 100f);
        Assert.Equal(respawn, Decode(respawn.Encode(), MessageType.PlayerRespawn, PlayerRespawnMessage.Read));

        var open = new ContainerOpenRequestMessage(0, new Int3(1, 2, 3));
        Assert.Equal(open, Decode(open.Encode(), MessageType.ContainerOpenRequest, ContainerOpenRequestMessage.Read));

        var sync = new ContainerSyncMessage(0, new Int3(1, 2, 3), 4, [new ItemStack(10, 5), null, new ItemStack(15, 1)]);
        var syncOut = Decode(sync.Encode(), MessageType.ContainerSync, ContainerSyncMessage.Read);
        Assert.Equal(sync.Revision, syncOut.Revision);
        Assert.Equal(sync.Slots, syncOut.Slots);

        var close = new ContainerCloseMessage(0, new Int3(1, 2, 3));
        Assert.Equal(close, Decode(close.Encode(), MessageType.ContainerClose, ContainerCloseMessage.Read));

        var seatReq = new ConsoleSeatRequestMessage(1, new Int3(1, 1, 1), Sit: true);
        Assert.Equal(seatReq, Decode(seatReq.Encode(), MessageType.ConsoleSeatRequest, ConsoleSeatRequestMessage.Read));

        var seatState = new ConsoleSeatStateMessage(1, new Int3(1, 1, 1), OccupantPlayerId: 2);
        Assert.Equal(seatState, Decode(seatState.Encode(), MessageType.ConsoleSeatState, ConsoleSeatStateMessage.Read));
    }

    [Fact]
    public void BlockPlaceAndRemove_UpdateAuthoritativeGridScoreboardAndExportSnapshot()
    {
        var world = WorldSnapshotChunkerTests.CreateRichWorldSnapshot();
        var hub = new InMemoryNetHub();
        using var serverSession = new ServerSession(hub.Server, world.Itemset.Fingerprint);
        using var worldServer = new WorldSyncServer(serverSession, world);
        serverSession.Start(NetProtocol.DefaultPort);

        using var c1Session = new ClientSession(hub.CreateClient(), world.Itemset.Fingerprint, "Builder");
        using var c2Session = new ClientSession(hub.CreateClient(), world.Itemset.Fingerprint, "Observer");
        using var c1 = new WorldSyncClient(c1Session);
        using var c2 = new WorldSyncClient(c2Session);

        var c2Deltas = new List<BlockDeltaMessage>();
        c2.BlockDeltaReceived += d => c2Deltas.Add(d);

        c1Session.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c2Session.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(serverSession, c1Session, c2Session);

        // Place on static world + place on ship
        var staticCell = new Int3(5, 5, 5);
        var shipCell = new Int3(0, 1, 0);
        Assert.True(c1.RequestPlaceBlock(NetWorldIds.StaticWorldGridId, staticCell, blockId: 42, orientation: 9));
        Assert.True(c1.RequestPlaceBlock(gridId: 1, shipCell, blockId: 15, orientation: 3));
        PumpAll(serverSession, c1Session, c2Session);

        Assert.Equal(42, worldServer.GetBlockAt(0, staticCell));
        Assert.Equal(9, worldServer.GetOrientationAt(0, staticCell));
        Assert.Equal(15, worldServer.GetBlockAt(1, shipCell));
        Assert.Equal(3, worldServer.GetOrientationAt(1, shipCell));
        Assert.Equal(2, c2Deltas.Count);

        // Scoreboard reflects 2 placed blocks
        Assert.True(serverSession.TryGetPlayer(1, out var sp));
        Assert.Equal(2, sp!.BlocksPlaced);

        // Remove the static block
        Assert.True(c1.RequestRemoveBlock(NetWorldIds.StaticWorldGridId, staticCell));
        PumpAll(serverSession, c1Session, c2Session);

        Assert.Equal(WorldSnapshot.AirBlockId, worldServer.GetBlockAt(0, staticCell));
        Assert.Equal(3, c2Deltas.Count);
        Assert.True(c2Deltas[2].IsRemoval);

        // Exported snapshot preserves the ship block and reflects the static removal
        var exported = worldServer.ExportSnapshot();
        int shipIdx = WorldSnapshot.CellIndex(exported.Ships[0].Size, shipCell.X, shipCell.Y, shipCell.Z);
        Assert.Equal(15, exported.Ships[0].Palette[exported.Ships[0].Cells[shipIdx]]);
        Assert.Contains(exported.Ships[0].Turned, t => t.Cell == shipCell && t.Orientation == 3);
        int staticIdx = WorldSnapshot.CellIndex(exported.Size, staticCell.X, staticCell.Y, staticCell.Z);
        Assert.Equal(WorldSnapshot.Air, exported.Cells[staticIdx]);
    }

    [Fact]
    public void ShipMotionFloatingItemsProjectilesAndCreatures_SyncToClients()
    {
        var world = WorldSnapshotChunkerTests.CreateRichWorldSnapshot();
        var hub = new InMemoryNetHub();
        using var serverSession = new ServerSession(hub.Server, world.Itemset.Fingerprint);
        using var worldServer = new WorldSyncServer(serverSession, world);
        serverSession.Start(NetProtocol.DefaultPort);

        using var c1Session = new ClientSession(hub.CreateClient(), world.Itemset.Fingerprint, "Pilot");
        using var c1 = new WorldSyncClient(c1Session);

        FloatingItemSyncMessage? gotItems = null;
        ProjectileSpawnMessage? gotSpawn = null;
        ProjectileHitMessage? gotHit = null;
        CreatureSyncMessage? gotCreatures = null;
        c1.FloatingItemSyncReceived += m => gotItems = m;
        c1.ProjectileSpawnReceived += m => gotSpawn = m;
        c1.ProjectileHitReceived += m => gotHit = m;
        c1.CreatureSyncReceived += m => gotCreatures = m;

        c1Session.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(serverSession, c1Session);

        var shipRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        Assert.True(worldServer.PublishShipMotion(1, new Vector3(20f, 1f, -3f), shipRot, Vector3.UnitZ * 4f, Vector3.UnitY * 0.2f));
        worldServer.BroadcastFloatingItems([
            new FloatingItemEntry(1, FloatingItemAction.Spawn, 10, 2, new Vector3(1, 2, 3), Vector3.Zero, 0),
        ]);
        worldServer.BroadcastProjectileSpawn(new ProjectileSpawnMessage(5, 1, 2, Vector3.Zero, Vector3.UnitZ * 30f, 15f, 1));
        worldServer.BroadcastProjectileHit(new ProjectileHitMessage(5, new Vector3(0, 0, 10), 0, new Int3(0, 0, 10), true, 0, 0, 15f, 2));
        worldServer.BroadcastCreatures([
            new CreatureNetState(7, CreatureKind.Needle, NetWorldIds.FreeSpaceGridId, new Vector3(8, 0, 0), -Vector3.UnitX, 20f, CreatureNetFlags.Attacking),
        ]);
        PumpAll(serverSession, c1Session);

        Assert.True(c1.ShipMotions.TryGetValue(1, out var motion));
        Assert.Equal(new Vector3(20f, 1f, -3f), motion!.Position);
        Assert.Equal(new Vector3(20f, 1f, -3f), worldServer.ExportSnapshot().Ships[0].Position);
        Assert.NotNull(gotItems);
        Assert.Single(gotItems!.Entries);
        Assert.NotNull(gotSpawn);
        Assert.Equal(5, gotSpawn!.ProjectileId);
        Assert.NotNull(gotHit);
        Assert.True(gotHit!.HitBlock);
        Assert.NotNull(gotCreatures);
        Assert.Equal(CreatureKind.Needle, gotCreatures!.Creatures[0].Kind);
    }

    [Fact]
    public void ClientPredictionBuffer_ReconcilesSmoothlySnapsAndReplaysUnackedInputs()
    {
        var buffer = new ClientPredictionBuffer(positionErrorThreshold: 0.15f, snapThreshold: 4.0f, smoothCorrectionFactor: 0.5f);

        var i1 = buffer.RecordLocalInput(0.05, new Vector3(1f, 0f, 0f), Quaternion.Identity, Vector3.UnitX, PlayerNetFlags.None);
        var i2 = buffer.RecordLocalInput(0.10, new Vector3(2f, 0f, 0f), Quaternion.Identity, Vector3.UnitX, PlayerNetFlags.None);
        var i3 = buffer.RecordLocalInput(0.15, new Vector3(3f, 0f, 0f), Quaternion.Identity, Vector3.UnitX, PlayerNetFlags.None);
        Assert.Equal(3, buffer.BufferedCount);

        // Accurate server ack for i1 -> zero error, no correction, i2 & i3 retained
        var noErr = buffer.Reconcile(
            new PlayerNetState(1, i1.InputSeq, new Vector3(1.05f, 0f, 0f), Quaternion.Identity, Vector3.UnitX, 100f, 100f, PlayerNetFlags.None, 0),
            new Vector3(3f, 0f, 0f), Quaternion.Identity, Vector3.UnitX);
        Assert.False(noErr.Corrected);
        Assert.Equal(2, buffer.BufferedCount);

        // Moderate server correction on i2 -> smoothly blended toward corrected position
        var smooth = buffer.Reconcile(
            new PlayerNetState(1, i2.InputSeq, new Vector3(1.0f, 0f, 0f), Quaternion.Identity, Vector3.UnitX, 100f, 100f, PlayerNetFlags.None, 0),
            new Vector3(3f, 0f, 0f), Quaternion.Identity, Vector3.UnitX);
        Assert.True(smooth.Corrected);
        Assert.False(smooth.Snapped);
        Assert.Equal(2.5f, smooth.ResolvedPosition.X, precision: 3); // halfway between 3.0 and (3.0 - 1.0)
        Assert.Equal(1, buffer.BufferedCount);

        // Replay unacked input i3 with deterministic step callback
        buffer.Clear();
        var r1 = buffer.RecordLocalInput(0.20, new Vector3(1f, 0f, 0f), Quaternion.Identity, Vector3.UnitX * 10f, PlayerNetFlags.None);
        _ = buffer.RecordLocalInput(0.25, new Vector3(2f, 0f, 0f), Quaternion.Identity, Vector3.UnitX * 10f, PlayerNetFlags.None);
        var replayed = buffer.Reconcile(
            new PlayerNetState(1, r1.InputSeq, new Vector3(0.5f, 0f, 0f), Quaternion.Identity, Vector3.UnitX * 10f, 100f, 100f, PlayerNetFlags.None, 0),
            new Vector3(2f, 0f, 0f), Quaternion.Identity, Vector3.UnitX * 10f,
            replayStep: (pos, vel, sample) => (pos + sample.Velocity * 0.1f, sample.Velocity));
        Assert.True(replayed.Corrected);
        Assert.True(replayed.Snapped);
        Assert.Equal(1, replayed.ReplayedInputCount);
        Assert.Equal(1.5f, replayed.ResolvedPosition.X, precision: 3);

        // Large teleport error (>= snapThreshold) snaps immediately
        var snap = buffer.Reconcile(
            new PlayerNetState(1, i3.InputSeq, new Vector3(50f, 0f, 0f), Quaternion.Identity, Vector3.Zero, 100f, 100f, PlayerNetFlags.None, 0),
            new Vector3(1.5f, 0f, 0f), Quaternion.Identity, Vector3.Zero);
        Assert.True(snap.Corrected);
        Assert.True(snap.Snapped);
        Assert.Equal(new Vector3(50f, 0f, 0f), snap.ResolvedPosition);
    }

    [Fact]
    public void RemotePlayerInterpolator_SamplesSmoothlyWithClInterpAndCapsExtrapolation()
    {
        var interp = new RemotePlayerInterpolator(interpolationDelaySeconds: 0.1, maxExtrapolationSeconds: 0.25);

        interp.PushSnapshot(1.0, new PlayerNetState(2, 1, new Vector3(0f, 0f, 0f), Quaternion.Identity, new Vector3(10f, 0f, 0f), 100f, 100f, PlayerNetFlags.None, 0));
        interp.PushSnapshot(1.1, new PlayerNetState(2, 2, new Vector3(1f, 0f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f), new Vector3(10f, 0f, 0f), 100f, 100f, PlayerNetFlags.None, 0));

        // Stale out-of-order packet and NaN packet must be ignored
        interp.PushSnapshot(0.9, new PlayerNetState(2, 0, new Vector3(-999f, 0f, 0f), Quaternion.Identity, Vector3.Zero, 100f, 100f, PlayerNetFlags.None, 0));
        interp.PushSnapshot(1.2, new PlayerNetState(2, 3, new Vector3(float.NaN, 0f, 0f), Quaternion.Identity, Vector3.Zero, 100f, 100f, PlayerNetFlags.None, 0));

        // At now = 1.15 with cl_interp = 0.1 -> renderTime = 1.05 (exact midpoint between 1.0 and 1.1)
        Assert.True(interp.TrySample(2, nowSeconds: 1.15, out var mid));
        Assert.Equal(0.5f, mid.Position.X, precision: 3);
        Assert.True(float.IsFinite(mid.LookOrientation.W));

        // Long stall: now = 5.0 -> renderTime = 4.9 -> extrapolation capped at 0.25 s (1.0 + 10 * 0.25 = 3.5)
        Assert.True(interp.TrySample(2, nowSeconds: 5.0, out var capped));
        Assert.Equal(3.5f, capped.Position.X, precision: 3);
    }

    [Fact]
    public void Containers_PushOnOpenAndChange_LastWriteWins_NoLocking_AndCloseStopsSync()
    {
        var world = WorldSnapshotChunkerTests.CreateRichWorldSnapshot();
        var hub = new InMemoryNetHub();
        using var serverSession = new ServerSession(hub.Server, world.Itemset.Fingerprint);
        using var worldServer = new WorldSyncServer(serverSession, world);
        serverSession.Start(NetProtocol.DefaultPort);

        using var c1Session = new ClientSession(hub.CreateClient(), world.Itemset.Fingerprint, "Alice");
        using var c2Session = new ClientSession(hub.CreateClient(), world.Itemset.Fingerprint, "Bob");
        using var c1 = new WorldSyncClient(c1Session);
        using var c2 = new WorldSyncClient(c2Session);

        c1Session.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c2Session.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(serverSession, c1Session, c2Session);

        var chestCell = new Int3(1, 2, 3);
        int c1Updates = 0;
        int c2Updates = 0;
        c1.ContainerSyncReceived += _ => c1Updates++;
        c2.ContainerSyncReceived += _ => c2Updates++;

        // Both clients open the SAME chest concurrently (no locking, as in the original)
        Assert.True(c1.RequestOpenContainer(0, chestCell));
        Assert.True(c2.RequestOpenContainer(0, chestCell));
        PumpAll(serverSession, c1Session, c2Session);

        Assert.Equal(1, c1Updates);
        Assert.Equal(1, c2Updates);
        Assert.Equal(new ItemStack(15, 9), c1.GetOpenContainerSlots(0, chestCell)![0]);
        Assert.Equal(new ItemStack(15, 9), c2.GetOpenContainerSlots(0, chestCell)![0]);

        // Client 1 writes -> pushed to BOTH clients
        Assert.True(c1.SendContainerUpdate(0, chestCell, [new ItemStack(10, 4), new ItemStack(15, 9), null]));
        PumpAll(serverSession, c1Session, c2Session);

        Assert.Equal(2, c1Updates);
        Assert.Equal(2, c2Updates);
        Assert.Equal(new ItemStack(10, 4), c2.GetOpenContainerSlots(0, chestCell)![0]);

        // Client 2 overwrites -> last write wins, pushed to BOTH clients
        Assert.True(c2.SendContainerUpdate(0, chestCell, [new ItemStack(99, 1), null, null]));
        PumpAll(serverSession, c1Session, c2Session);

        Assert.Equal(3, c1Updates);
        Assert.Equal(3, c2Updates);
        Assert.Equal(new ItemStack(99, 1), c1.GetOpenContainerSlots(0, chestCell)![0]);

        // Client 1 closes -> subsequent Client 2 edit no longer pushes to Client 1
        Assert.True(c1.CloseContainer(0, chestCell));
        PumpAll(serverSession, c1Session, c2Session);

        Assert.True(c2.SendContainerUpdate(0, chestCell, [new ItemStack(77, 12), null, null]));
        PumpAll(serverSession, c1Session, c2Session);

        Assert.Equal(3, c1Updates); // stopped receiving pushes after close
        Assert.Equal(4, c2Updates);
        Assert.Equal(new ItemStack(77, 12), c2.GetOpenContainerSlots(0, chestCell)![0]);

        // Exported world snapshot persists the last write
        var savedChest = Assert.Single(worldServer.ExportSnapshot().Containers);
        Assert.Equal(new ItemStack(77, 12), savedChest.Slots[0]);
    }

    [Fact]
    public void ConsoleSeatAndCombat_EnforceExclusivity_VacateOnDamageDeathAndDisconnect()
    {
        var world = WorldSnapshotChunkerTests.CreateRichWorldSnapshot();
        var hub = new InMemoryNetHub();
        using var serverSession = new ServerSession(hub.Server, world.Itemset.Fingerprint);
        using var worldServer = new WorldSyncServer(serverSession, world);
        serverSession.Start(NetProtocol.DefaultPort);

        using var c1Session = new ClientSession(hub.CreateClient(), world.Itemset.Fingerprint, "Captain");
        using var c2Session = new ClientSession(hub.CreateClient(), world.Itemset.Fingerprint, "CoPilot");
        using var c1 = new WorldSyncClient(c1Session);
        using var c2 = new WorldSyncClient(c2Session);

        PlayerDeathMessage? seenDeath = null;
        PlayerRespawnMessage? seenRespawn = null;
        c2.PlayerDeathReceived += m => seenDeath = m;
        c2.PlayerRespawnReceived += m => seenRespawn = m;

        c1Session.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c2Session.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(serverSession, c1Session, c2Session);

        var seatCell = new Int3(1, 1, 1);

        // Client 1 takes the console seat on ship 1
        Assert.True(c1.RequestConsoleSeat(1, seatCell, sit: true));
        PumpAll(serverSession, c1Session, c2Session);
        Assert.Equal(1, worldServer.GetConsoleOccupant(1, seatCell));
        Assert.Equal(1, c2.GetConsoleOccupant(1, seatCell));

        // Client 2 cannot steal the occupied seat
        Assert.True(c2.RequestConsoleSeat(1, seatCell, sit: true));
        PumpAll(serverSession, c1Session, c2Session);
        Assert.Equal(1, worldServer.GetConsoleOccupant(1, seatCell));

        // Taking damage ejects Client 1 from the console (as in the original)
        Assert.True(worldServer.ApplyPlayerDamage(1, rawDamage: 20f, appliedDamage: 20f, Vector3.UnitX, "Needle"));
        PumpAll(serverSession, c1Session, c2Session);
        Assert.Equal(0, worldServer.GetConsoleOccupant(1, seatCell));
        Assert.Equal(0, c2.GetConsoleOccupant(1, seatCell));
        Assert.True(worldServer.TryGetPlayerState(1, out var damagedState));
        Assert.False(damagedState.Flags.HasFlag(PlayerNetFlags.Seated));

        // Lethal damage broadcasts death and increments scoreboard Deaths
        Assert.True(worldServer.ApplyPlayerDamage(1, rawDamage: 200f, appliedDamage: 200f, Vector3.Zero, "Asteroid impact"));
        PumpAll(serverSession, c1Session, c2Session);
        Assert.NotNull(seenDeath);
        Assert.Equal(1, seenDeath!.PlayerId);
        Assert.True(serverSession.TryGetPlayer(1, out var sp1));
        Assert.Equal(1, sp1!.Deaths);

        // Respawn restores health and clears Dead flag
        Assert.True(worldServer.RespawnPlayer(1, new Vector3(75f, 0f, 0f), Quaternion.Identity));
        PumpAll(serverSession, c1Session, c2Session);
        Assert.NotNull(seenRespawn);
        Assert.Equal(new Vector3(75f, 0f, 0f), seenRespawn!.Position);
        Assert.True(worldServer.TryGetPlayerState(1, out var respawnedState));
        Assert.False(respawnedState.Flags.HasFlag(PlayerNetFlags.Dead));

        // Client 2 sits, then disconnects -> seat auto-vacates
        Assert.True(c2.RequestConsoleSeat(1, seatCell, sit: true));
        PumpAll(serverSession, c1Session, c2Session);
        Assert.Equal(2, worldServer.GetConsoleOccupant(1, seatCell));

        c2Session.Disconnect("Left");
        PumpAll(serverSession, c1Session, c2Session);
        Assert.Equal(0, worldServer.GetConsoleOccupant(1, seatCell));
        Assert.Equal(0, c1.GetConsoleOccupant(1, seatCell));
    }

    [Fact]
    public void MalformedWorldPackets_DropOffenderWithoutCrashingServerOrHealthyClients()
    {
        var world = WorldSnapshotChunkerTests.CreateRichWorldSnapshot();
        var hub = new InMemoryNetHub();
        using var serverSession = new ServerSession(hub.Server, world.Itemset.Fingerprint);
        using var worldServer = new WorldSyncServer(serverSession, world);
        serverSession.Start(NetProtocol.DefaultPort);

        var tHealthy = hub.CreateClient();
        var tBad = hub.CreateClient();
        using var healthySession = new ClientSession(tHealthy, world.Itemset.Fingerprint, "Healthy");
        using var badSession = new ClientSession(tBad, world.Itemset.Fingerprint, "Attacker");
        using var healthyClient = new WorldSyncClient(healthySession);
        using var badClient = new WorldSyncClient(badSession);

        healthySession.Connect("127.0.0.1", NetProtocol.DefaultPort);
        badSession.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(serverSession, healthySession, badSession);
        Assert.Equal(2, serverSession.PlayerCount);

        // Attacker sends server-only BlockDelta packet -> dropped without affecting Healthy
        byte[] illegal = new BlockDeltaMessage(0, new Int3(0, 0, 0), 10, 0, 0, 0).Encode();
        hub.InjectRawFromClient(tBad, illegal);
        PumpAll(serverSession, healthySession, badSession);

        Assert.False(tBad.IsConnected);
        Assert.Equal(1, serverSession.PlayerCount);
        Assert.True(healthyClient.RequestPlaceBlock(0, new Int3(6, 6, 6), 10, 0));
        PumpAll(serverSession, healthySession);
        Assert.Equal(10, worldServer.GetBlockAt(0, new Int3(6, 6, 6)));
    }

    static T Decode<T>(byte[] packet, MessageType expectedType, Func<NetBinaryReader, T> read)
    {
        MessageType actual = NetProtocol.DecodeHeader(packet.AsMemory(), out ReadOnlyMemory<byte> payload);
        Assert.Equal(expectedType, actual);
        return read(new NetBinaryReader(payload));
    }
}
