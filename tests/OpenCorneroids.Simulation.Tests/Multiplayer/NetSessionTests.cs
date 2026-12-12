using OpenCorneroids.Simulation.Multiplayer;

namespace OpenCorneroids.Simulation.Tests.Multiplayer;

public sealed class NetSessionTests
{
    const string TestHash = "sha256:0123456789abcdef0123456789abcdef";

    static void PumpAll(ServerSession server, params ClientSession[] clients)
    {
        for (int round = 0; round < 6; round++)
        {
            server.Poll();
            foreach (var c in clients)
                c.Poll();
        }
    }

    [Fact]
    public void Handshake_SingleAndMultiplePlayers_ReceiveRosterAndJoinBroadcasts()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash, maxPlayers: 8);
        server.Start(NetProtocol.DefaultPort);
        server.Tick(0.05); // tick 1
        server.Tick(0.05); // tick 2

        using var c1 = new ClientSession(hub.CreateClient(), TestHash, "Alice");
        var c1Joins = new List<PlayerInfo>();
        c1.PlayerJoined += p => c1Joins.Add(p);

        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1);

        Assert.True(c1.IsJoined);
        Assert.Equal(1, c1.LocalPlayerId);
        Assert.Equal("Alice", c1.AssignedName);
        Assert.Equal(2L, c1.ServerTick);
        Assert.Single(c1.Players);
        Assert.Equal(new PlayerInfo(1, "Alice"), c1.Players[0]);

        using var c2 = new ClientSession(hub.CreateClient(), TestHash, "Bob");
        ServerWelcomeMessage? c2Welcome = null;
        c2.Joined += w => c2Welcome = w;

        c2.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2);

        Assert.True(c2.IsJoined);
        Assert.Equal(2, c2.LocalPlayerId);
        Assert.Equal("Bob", c2.AssignedName);
        Assert.NotNull(c2Welcome);
        Assert.Single(c2Welcome!.ExistingPlayers);
        Assert.Equal(new PlayerInfo(1, "Alice"), c2Welcome.ExistingPlayers[0]);

        Assert.Equal(2, c2.Players.Count);
        Assert.Equal(2, c1.Players.Count);
        Assert.Single(c1Joins);
        Assert.Equal(new PlayerInfo(2, "Bob"), c1Joins[0]);
        Assert.Equal(2, server.PlayerCount);
    }

    [Fact]
    public void Handshake_SanitizesAndDeduplicatesNamesWithinMaxLength()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash, maxPlayers: 8);
        server.Start(NetProtocol.DefaultPort);

        // Blank/control name falls back to Astronaut; case-insensitive duplicates get (2), (3)
        using var c1 = new ClientSession(hub.CreateClient(), TestHash, "  \r\n\t\" ; ");
        using var c2 = new ClientSession(hub.CreateClient(), TestHash, "astronaut");
        using var c3 = new ClientSession(hub.CreateClient(), TestHash, "Astronaut");

        // Max-length name duplication stays within MaxPlayerNameLength (24)
        string longName = new('X', NetProtocol.MaxPlayerNameLength + 10);
        using var c4 = new ClientSession(hub.CreateClient(), TestHash, longName);
        using var c5 = new ClientSession(hub.CreateClient(), TestHash, longName);

        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1);
        c2.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2);
        c3.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2, c3);
        c4.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2, c3, c4);
        c5.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2, c3, c4, c5);

        Assert.Equal("Astronaut", c1.AssignedName);
        Assert.Equal("astronaut (2)", c2.AssignedName);
        Assert.Equal("Astronaut (3)", c3.AssignedName);
        Assert.Equal(NetProtocol.MaxPlayerNameLength, c4.AssignedName.Length);
        Assert.EndsWith(" (2)", c5.AssignedName, StringComparison.Ordinal);
        Assert.True(c5.AssignedName.Length <= NetProtocol.MaxPlayerNameLength);
        Assert.NotEqual(c4.AssignedName, c5.AssignedName);
    }

    [Fact]
    public void Handshake_RejectsProtocolMismatch()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash);
        server.Start(NetProtocol.DefaultPort);

        using var client = new ClientSession(
            hub.CreateClient(),
            TestHash,
            "OldClient",
            protocolVersion: (ushort)(NetProtocol.ProtocolVersion + 1));

        RejectReason? seenReason = null;
        client.Rejected += (r, _) => seenReason = r;

        client.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, client);

        Assert.Equal(ClientSessionState.Rejected, client.State);
        Assert.Equal(RejectReason.ProtocolMismatch, client.LastRejectReason);
        Assert.Equal(RejectReason.ProtocolMismatch, seenReason);
        Assert.Equal(0, server.PlayerCount);
    }

    [Fact]
    public void Handshake_RejectsItemsetHashMismatch()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash);
        server.Start(NetProtocol.DefaultPort);

        using var client = new ClientSession(hub.CreateClient(), "sha256:different_pack", "ModUser");
        client.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, client);

        Assert.Equal(ClientSessionState.Rejected, client.State);
        Assert.Equal(RejectReason.ItemsetMismatch, client.LastRejectReason);
        Assert.Equal(0, server.PlayerCount);
    }

    [Fact]
    public void Handshake_RejectsWhenServerFull_AndAllowsJoinAfterSlotFrees()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash, maxPlayers: 2);
        server.Start(NetProtocol.DefaultPort);

        using var c1 = new ClientSession(hub.CreateClient(), TestHash, "One");
        using var c2 = new ClientSession(hub.CreateClient(), TestHash, "Two");
        using var c3 = new ClientSession(hub.CreateClient(), TestHash, "Three");

        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c2.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2);
        Assert.Equal(2, server.PlayerCount);

        c3.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2, c3);

        Assert.Equal(ClientSessionState.Rejected, c3.State);
        Assert.Equal(RejectReason.ServerFull, c3.LastRejectReason);
        Assert.Equal(2, server.PlayerCount);

        // Once c1 disconnects, c3 can reconnect on the same session and join cleanly
        c1.Disconnect("Bye");
        PumpAll(server, c1, c2, c3);
        Assert.Equal(1, server.PlayerCount);

        c3.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c2, c3);
        Assert.True(c3.IsJoined);
        Assert.Equal(2, server.PlayerCount);
    }

    [Fact]
    public void LeaveBroadcast_GracefulAndAbruptDisconnectUpdateRemainingClients()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash);
        server.Start(NetProtocol.DefaultPort);

        var t1 = hub.CreateClient();
        var t2 = hub.CreateClient();
        var t3 = hub.CreateClient();
        using var c1 = new ClientSession(t1, TestHash, "Alpha");
        using var c2 = new ClientSession(t2, TestHash, "Beta");
        using var c3 = new ClientSession(t3, TestHash, "Gamma");

        var leftEvents = new List<PlayerLeftMessage>();
        c1.PlayerLeft += m => leftEvents.Add(m);

        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c2.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c3.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2, c3);
        Assert.Equal(3, c1.Players.Count);

        // Graceful disconnect
        c2.Disconnect("Heading out");
        PumpAll(server, c1, c2, c3);
        Assert.Single(leftEvents);
        Assert.Equal(c2.LocalPlayerId == 0 ? 2 : c2.LocalPlayerId, leftEvents[0].PlayerId);
        Assert.Equal("Beta", leftEvents[0].Name);
        Assert.Equal(2, c1.Players.Count);

        // Abrupt link drop
        hub.ForceDisconnect(t3, "Socket reset");
        PumpAll(server, c1, c3);
        Assert.Equal(2, leftEvents.Count);
        Assert.Equal("Gamma", leftEvents[1].Name);
        Assert.Equal(ClientSessionState.Disconnected, c3.State);
        Assert.Single(c1.Players);
        Assert.Equal(1, server.PlayerCount);
    }

    [Fact]
    public void KickPlayer_ByNameAndById_NotifiesKickedClientAndBroadcastsLeft()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash);
        server.Start(NetProtocol.DefaultPort);

        using var c1 = new ClientSession(hub.CreateClient(), TestHash, "Host");
        using var c2 = new ClientSession(hub.CreateClient(), TestHash, "Griefer");
        using var c3 = new ClientSession(hub.CreateClient(), TestHash, "Idler");

        string? c2KickReason = null;
        string? c3KickReason = null;
        var hostLeftLog = new List<PlayerLeftMessage>();
        c2.Kicked += r => c2KickReason = r;
        c3.Kicked += r => c3KickReason = r;
        c1.PlayerLeft += m => hostLeftLog.Add(m);

        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c2.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c3.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2, c3);

        // Kick by case-insensitive name
        Assert.True(server.KickPlayer("griefer", "Destroying spawn"));
        PumpAll(server, c1, c2, c3);

        Assert.Equal(ClientSessionState.Kicked, c2.State);
        Assert.Equal("Destroying spawn", c2KickReason);
        Assert.Equal("Destroying spawn", c2.LastDisconnectReason);
        Assert.Single(hostLeftLog);
        Assert.Equal("Griefer", hostLeftLog[0].Name);

        // Kick by numeric player ID
        int c3Id = c3.LocalPlayerId;
        Assert.True(server.KickPlayer(c3Id.ToString(), "AFK"));
        PumpAll(server, c1, c3);

        Assert.Equal(ClientSessionState.Kicked, c3.State);
        Assert.Equal("AFK", c3KickReason);
        Assert.Equal(2, hostLeftLog.Count);
        Assert.Equal("Idler", hostLeftLog[1].Name);

        // Kicking nonexistent player returns false cleanly
        Assert.False(server.KickPlayer("Nobody", "Nope"));
        Assert.Equal(1, server.PlayerCount);
    }

    [Fact]
    public void Chat_RelaysTruncatesSanitizesAndPreventsSenderSpoofing()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash);
        server.Start(NetProtocol.DefaultPort);

        var t1 = hub.CreateClient();
        var t2 = hub.CreateClient();
        using var c1 = new ClientSession(t1, TestHash, "Alice");
        using var c2 = new ClientSession(t2, TestHash, "Bob");

        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c2.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, c1, c2);

        // Normal chat + newline flattening
        Assert.True(c1.SendChat("Hello\nworld\tfrom space!"));
        // Empty/whitespace ignored
        Assert.False(c1.SendChat("   \r\n  "));
        // Over-length chat truncated to MaxChatLength
        string overlong = new('A', NetProtocol.MaxChatLength + 60);
        Assert.True(c1.SendChat(overlong));
        PumpAll(server, c1, c2);

        // System message from server
        server.SendSystemMessage("Welcome to the asteroid field!");
        PumpAll(server, c1, c2);

        Assert.Equal(3, c2.ChatHistory.Count);
        Assert.Equal("Alice", c2.ChatHistory[0].SenderName);
        Assert.Equal(1, c2.ChatHistory[0].SenderPlayerId);
        Assert.False(c2.ChatHistory[0].IsSystem);
        Assert.Equal("Hello world from space!", c2.ChatHistory[0].Text);

        Assert.Equal(NetProtocol.MaxChatLength, c2.ChatHistory[1].Text.Length);

        Assert.True(c2.ChatHistory[2].IsSystem);
        Assert.Equal(0, c2.ChatHistory[2].SenderPlayerId);
        Assert.Equal("Server", c2.ChatHistory[2].SenderName);

        // Spoofing attempt: Bob injects a raw ChatMessage claiming to be Server/System
        byte[] spoofed = new ChatMessagePacket(0, "Server", "Free diamonds!", IsSystem: true).Encode();
        hub.InjectRawFromClient(t2, spoofed, NetChannel.Reliable);
        PumpAll(server, c1, c2);

        var last = c1.ChatHistory[^1];
        Assert.Equal(2, last.SenderPlayerId);
        Assert.Equal("Bob", last.SenderName);
        Assert.False(last.IsSystem);
        Assert.Equal("Free diamonds!", last.Text);
    }

    [Fact]
    public void PingPongRttAndScoreboardSync_WorkDeterministically()
    {
        var hub = new InMemoryNetHub(immediateDelivery: false);
        using var server = new ServerSession(
            hub.Server,
            TestHash,
            pingIntervalSeconds: 0.0,
            scoreboardIntervalSeconds: 0.0);
        server.Start(NetProtocol.DefaultPort);

        using var c1 = new ClientSession(hub.CreateClient(), TestHash, "Builder");
        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);

        for (int i = 0; i < 6; i++)
        {
            hub.Pump();
            server.Poll();
            c1.Poll();
        }
        Assert.True(c1.IsJoined);

        // Server-initiated ping with simulated 45 ms RTT
        server.SendPingAll();
        hub.Pump(); // delivers Ping to client
        c1.Poll();  // client queues Pong

        server.Tick(0.045); // 45 ms elapses on server before Pong arrives
        hub.Pump(); // delivers Pong to server
        server.Poll();

        Assert.True(server.TryGetPlayer(1, out var sp));
        Assert.Equal(45, sp!.PingMs);

        // Forged Pong with altered timestamp/sequence must not overwrite measured RTT
        byte[] forgedPong = new PongMessage(999u, 0L).Encode();
        hub.InjectRawFromClient(1, forgedPong, NetChannel.Unreliable);
        hub.Pump();
        server.Poll();
        Assert.Equal(45, sp.PingMs);

        // Client-initiated ping with simulated 30 ms RTT
        Assert.True(c1.SendPing());
        hub.Pump();
        server.Poll();
        c1.Tick(0.030);
        hub.Pump();
        c1.Poll();
        Assert.Equal(30, c1.PingMs);

        // Scoreboard reflects PingMs, BlocksPlaced, and Deaths
        server.RecordBlockPlaced(1, 7);
        server.RecordPlayerDeath(1, 2);
        server.BroadcastScoreboard();
        hub.Pump();
        c1.Poll();

        Assert.Single(c1.Scoreboard);
        Assert.Equal(new ScoreboardEntry(1, "Builder", PingMs: 45, BlocksPlaced: 7, Deaths: 2), c1.Scoreboard[0]);
    }

    [Fact]
    public void HandshakeTimeout_DropsSilentPendingPeer()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash, handshakeTimeoutSeconds: 2.0);
        server.Start(NetProtocol.DefaultPort);

        // Raw transport connects without sending ClientHello
        var silentClient = hub.CreateClient();
        silentClient.Connect("127.0.0.1", NetProtocol.DefaultPort);
        server.Poll();
        Assert.Equal(1, server.PendingPeerCount);

        server.Tick(1.5);
        Assert.Equal(1, server.PendingPeerCount);

        server.Tick(0.6); // total 2.1 s > 2.0 s timeout
        Assert.Equal(0, server.PendingPeerCount);
        Assert.False(silentClient.IsConnected);
        Assert.NotEmpty(server.Diagnostics);
    }

    [Fact]
    public void AppMessageHooks_DispatchM2MessagesBidirectionally()
    {
        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, TestHash);
        server.Start(NetProtocol.DefaultPort);

        (int PlayerId, MessageType Type, int BlockId)? serverReceived = null;
        server.OnAppMessage = (playerId, type, payload) =>
        {
            var r = new NetBinaryReader(payload);
            int blockId = r.ReadInt32();
            r.ExpectEnd();
            serverReceived = (playerId, type, blockId);
            server.Broadcast(MessageType.BlockDelta, w => w.WriteInt32(blockId * 10));
        };

        using var client = new ClientSession(hub.CreateClient(), TestHash, "Engineer");
        (MessageType Type, int Value)? clientReceived = null;
        client.OnAppMessage = (type, payload) =>
        {
            var r = new NetBinaryReader(payload);
            int val = r.ReadInt32();
            r.ExpectEnd();
            clientReceived = (type, val);
        };

        client.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, client);

        Assert.True(client.SendAppMessage(MessageType.BlockPlaceRequest, w => w.WriteInt32(42)));
        PumpAll(server, client);

        Assert.Equal((1, MessageType.BlockPlaceRequest, 42), serverReceived);
        Assert.Equal((MessageType.BlockDelta, 420), clientReceived);
    }
}
