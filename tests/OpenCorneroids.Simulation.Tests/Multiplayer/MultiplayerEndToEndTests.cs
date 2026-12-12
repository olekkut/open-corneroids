using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Multiplayer;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Tests.Multiplayer;

public sealed class MultiplayerEndToEndTests
{
    static void PumpAll(ServerSession server, params ClientSession[] clients)
    {
        for (int round = 0; round < 12; round++)
        {
            server.Poll();
            foreach (var c in clients)
                c.Poll();
        }
    }

    [Fact]
    public void ServerAndClient_JoinSyncBuildSaveChatAndDisconnect()
    {
        var initialWorld = WorldSnapshotChunkerTests.CreateRichWorldSnapshot();

        var serverCvars = new CvarStore();
        serverCvars.Set(Cvars.MineReach, 7.0);
        serverCvars.Set(Cvars.PlayerSpeed, 6.0);

        var clientACvars = new CvarStore();
        var clientBCvars = new CvarStore();

        var hub = new InMemoryNetHub(immediateDelivery: true);
        using var serverSession = new ServerSession(hub.Server, initialWorld.Itemset.Fingerprint, maxPlayers: 8);
        using var worldServer = new WorldSyncServer(serverSession, initialWorld, serverCvars, snapshotChunkBytes: 128);
        serverSession.Start(NetProtocol.DefaultPort);

        using var clientASession = new ClientSession(hub.CreateClient(), initialWorld.Itemset.Fingerprint, "BuilderA");
        using var clientBSession = new ClientSession(hub.CreateClient(), initialWorld.Itemset.Fingerprint, "ObserverB");
        using var worldClientA = new WorldSyncClient(clientASession, clientACvars);
        using var worldClientB = new WorldSyncClient(clientBSession, clientBCvars);

        var observerDeltas = new List<BlockDeltaMessage>();
        var observerLeftEvents = new List<PlayerLeftMessage>();
        worldClientB.BlockDeltaReceived += d => observerDeltas.Add(d);
        clientBSession.PlayerLeft += l => observerLeftEvents.Add(l);

        // 1. Both clients join and receive chunked WorldSnapshot + locked sv_ cvars
        clientASession.Connect("127.0.0.1", NetProtocol.DefaultPort);
        clientBSession.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(serverSession, clientASession, clientBSession);

        Assert.True(clientASession.IsJoined);
        Assert.True(clientBSession.IsJoined);
        Assert.True(worldClientA.HasSnapshot);
        Assert.True(worldClientB.HasSnapshot);
        Assert.Equal(initialWorld.Name, worldClientA.LatestSnapshot!.Name);
        Assert.Equal(7.0, clientACvars.Get(Cvars.MineReach));
        Assert.Equal(6.0, clientACvars.Get(Cvars.PlayerSpeed));
        Assert.True(clientACvars.ServerRulesLocked);
        Assert.False(clientACvars.TrySet(Cvars.MineReach, 3.0, out _));

        // 2. Client A moves (prediction) and places blocks on static world and ship
        worldClientA.SendPlayerInput(new Vector3(4f, 5f, 6f), Quaternion.Identity, Vector3.Zero, PlayerNetFlags.Flashlight);
        var placedStaticCell = new Int3(4, 5, 6);
        var placedShipCell = new Int3(2, 2, 2);
        Assert.True(worldClientA.RequestPlaceBlock(NetWorldIds.StaticWorldGridId, placedStaticCell, blockId: 99, orientation: 13));
        Assert.True(worldClientA.RequestPlaceBlock(gridId: 1, placedShipCell, blockId: 55, orientation: 4));
        PumpAll(serverSession, clientASession, clientBSession);

        Assert.Equal(2, observerDeltas.Count);
        Assert.Equal(99, observerDeltas[0].BlockId);
        Assert.Equal(13, observerDeltas[0].Orientation);
        Assert.Equal(55, observerDeltas[1].BlockId);
        Assert.Equal(4, observerDeltas[1].Orientation);

        // 3. Server exports WorldSnapshot, writes .ocworld via WorldSaveFormat, and reads it back
        var exported = worldServer.ExportSnapshot(new DateTimeOffset(2026, 12, 12, 15, 30, 0, TimeSpan.Zero));
        using var saveStream = new MemoryStream();
        WorldSaveFormat.Write(saveStream, exported);
        saveStream.Position = 0;
        var reloaded = WorldSaveFormat.Read(saveStream);

        int savedStaticIdx = WorldSnapshot.CellIndex(reloaded.Size, placedStaticCell.X, placedStaticCell.Y, placedStaticCell.Z);
        Assert.Equal(99, reloaded.Palette[reloaded.Cells[savedStaticIdx]]);
        Assert.Contains(reloaded.Turned, t => t.Cell == placedStaticCell && t.Orientation == 13);

        int savedShipIdx = WorldSnapshot.CellIndex(reloaded.Ships[0].Size, placedShipCell.X, placedShipCell.Y, placedShipCell.Z);
        Assert.Equal(55, reloaded.Ships[0].Palette[reloaded.Ships[0].Cells[savedShipIdx]]);
        Assert.Contains(reloaded.Ships[0].Turned, t => t.Cell == placedShipCell && t.Orientation == 4);
        Assert.Equal("7", reloaded.Rules["sv_mine_reach"]);
        Assert.Equal("6", reloaded.Rules["sv_player_speed"]);
        Assert.Single(reloaded.Beacons);
        Assert.Single(reloaded.Containers);

        // 4. Bidirectional chat (client -> server -> all clients, and server system message -> clients)
        Assert.True(clientASession.SendChat("Placed the hull block!"));
        PumpAll(serverSession, clientASession, clientBSession);
        Assert.True(clientBSession.SendChat("Confirmed, looks great!"));
        PumpAll(serverSession, clientASession, clientBSession);
        serverSession.SendSystemMessage("World saved.");
        PumpAll(serverSession, clientASession, clientBSession);

        Assert.Equal(3, clientASession.ChatHistory.Count);
        Assert.Equal(3, clientBSession.ChatHistory.Count);
        Assert.Equal("BuilderA", clientBSession.ChatHistory[0].SenderName);
        Assert.Equal("Placed the hull block!", clientBSession.ChatHistory[0].Text);
        Assert.Equal("ObserverB", clientASession.ChatHistory[1].SenderName);
        Assert.True(clientASession.ChatHistory[2].IsSystem);
        Assert.Equal("World saved.", clientASession.ChatHistory[2].Text);

        // 5. Clean disconnect broadcasts PlayerLeft and unlocks client sv_ rules
        clientASession.Disconnect("See you next session");
        PumpAll(serverSession, clientASession, clientBSession);

        Assert.Equal(ClientSessionState.Disconnected, clientASession.State);
        Assert.False(clientACvars.ServerRulesLocked);
        Assert.Equal(1, serverSession.PlayerCount);
        Assert.Single(observerLeftEvents);
        Assert.Equal("BuilderA", observerLeftEvents[0].Name);
        Assert.Single(clientBSession.Players);
        Assert.Equal("ObserverB", clientBSession.Players[0].Name);
    }
}
