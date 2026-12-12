using System.Buffers.Binary;
using OpenCorneroids.Simulation.Multiplayer;

namespace OpenCorneroids.Simulation.Tests.Multiplayer;

public sealed class NetSessionSecurityTests
{
    const string TestHash = "sha256:security-test-hash";

    static void PumpAll(ServerSession server, params ClientSession[] clients)
    {
        for (int round = 0; round < 5; round++)
        {
            server.Poll();
            foreach (var c in clients)
                c.Poll();
        }
    }

    static (InMemoryNetHub Hub, ServerSession Server, ClientSession HealthyA, ClientSession HealthyB) CreateHealthyPair()
    {
        var hub = new InMemoryNetHub();
        var server = new ServerSession(hub.Server, TestHash, maxPlayers: 8);
        server.Start(NetProtocol.DefaultPort);

        var healthyA = new ClientSession(hub.CreateClient(), TestHash, "HealthyA");
        var healthyB = new ClientSession(hub.CreateClient(), TestHash, "HealthyB");
        healthyA.Connect("127.0.0.1", NetProtocol.DefaultPort);
        healthyB.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, healthyA, healthyB);

        Assert.True(healthyA.IsJoined);
        Assert.True(healthyB.IsJoined);
        return (hub, server, healthyA, healthyB);
    }

    static void AssertHealthyPairCanCommunicate(ServerSession server, ClientSession a, ClientSession b, string probe)
    {
        Assert.True(a.IsJoined);
        Assert.True(b.IsJoined);
        Assert.True(a.SendChat(probe));
        PumpAll(server, a, b);
        Assert.Contains(b.ChatHistory, m => m.Text == probe && m.SenderName == "HealthyA");
    }

    [Fact]
    public void TruncatedClientHello_AtEveryByteBoundary_NeverCrashesServerAndDropsAttacker()
    {
        var (hub, server, healthyA, healthyB) = CreateHealthyPair();
        using var _s = server;
        using var _a = healthyA;
        using var _b = healthyB;

        byte[] validHello = new ClientHelloMessage(NetProtocol.ProtocolVersion, TestHash, "Attacker").Encode();

        for (int truncatedLen = 0; truncatedLen < validHello.Length; truncatedLen++)
        {
            var attackerTransport = hub.CreateClient();
            attackerTransport.Connect("127.0.0.1", NetProtocol.DefaultPort);
            server.Poll(); // registers pending peer

            byte[] truncated = validHello[..truncatedLen];
            hub.InjectRawFromClient(attackerTransport, truncated);

            // Must NEVER throw
            server.Poll();

            Assert.False(attackerTransport.IsConnected);
            Assert.Equal(2, server.PlayerCount);
            Assert.Equal(0, server.PendingPeerCount);
        }

        Assert.NotEmpty(server.Diagnostics);
        AssertHealthyPairCanCommunicate(server, healthyA, healthyB, "Still alive after all truncations");
    }

    [Fact]
    public void EmptyAndOversizedAndUnknownPackets_DropOffenderAndKeepHealthyClientsAlive()
    {
        var (hub, server, healthyA, healthyB) = CreateHealthyPair();
        using var _s = server;
        using var _a = healthyA;
        using var _b = healthyB;

        byte[] oversized = new byte[NetProtocol.MaxPacketBytes + 128];
        oversized[0] = (byte)MessageType.ChatMessage;

        byte[][] badPackets =
        [
            [],
            oversized,
            [0x00],
            [0xFF, 0x01, 0x02],
            [0x1F, 0x00],
        ];

        foreach (byte[] payload in badPackets)
        {
            var attackerTransport = hub.CreateClient();
            using var attacker = new ClientSession(attackerTransport, TestHash, "BadPeer");
            attacker.Connect("127.0.0.1", NetProtocol.DefaultPort);
            PumpAll(server, healthyA, healthyB, attacker);
            Assert.True(attacker.IsJoined);
            Assert.Equal(3, server.PlayerCount);

            hub.InjectRawFromClient(attackerTransport, payload);
            PumpAll(server, healthyA, healthyB, attacker);

            Assert.False(attackerTransport.IsConnected);
            Assert.Equal(2, server.PlayerCount);
        }

        AssertHealthyPairCanCommunicate(server, healthyA, healthyB, "Healthy after bad packets");
    }

    [Fact]
    public void PreHandshakeChatAndAppPackets_RejectedAndNeverDispatched()
    {
        var (hub, server, healthyA, healthyB) = CreateHealthyPair();
        using var _s = server;
        using var _a = healthyA;
        using var _b = healthyB;

        bool appCalled = false;
        server.OnAppMessage = (_, _, _) => appCalled = true;
        int chatBefore = healthyA.ChatHistory.Count;

        byte[][] preHandshakePackets =
        [
            new ChatMessagePacket(99, "Ghost", "Sneaky chat", false).Encode(),
            new PingMessage(1u, 0L).Encode(),
            NetProtocol.EncodePacket(MessageType.BlockPlaceRequest, w => w.WriteInt32(1)),
        ];

        foreach (byte[] packet in preHandshakePackets)
        {
            var rawPeer = hub.CreateClient();
            rawPeer.Connect("127.0.0.1", NetProtocol.DefaultPort);
            server.Poll();
            Assert.Equal(1, server.PendingPeerCount);

            hub.InjectRawFromClient(rawPeer, packet);
            PumpAll(server, healthyA, healthyB);

            Assert.False(rawPeer.IsConnected);
            Assert.Equal(0, server.PendingPeerCount);
        }

        Assert.False(appCalled);
        Assert.Equal(chatBefore, healthyA.ChatHistory.Count);
        AssertHealthyPairCanCommunicate(server, healthyA, healthyB, "Pre-handshake blocked");
    }

    [Fact]
    public void ServerOnlyOrDuplicateHelloFromClient_DropsOffenderCleanly()
    {
        var (hub, server, healthyA, healthyB) = CreateHealthyPair();
        using var _s = server;
        using var _a = healthyA;
        using var _b = healthyB;

        byte[][] illegalFromClient =
        [
            new ClientHelloMessage(NetProtocol.ProtocolVersion, TestHash, "Dup").Encode(),
            new ServerWelcomeMessage(1, "Fake", 0, []).Encode(),
            new ServerRejectMessage(RejectReason.Other, "Fake").Encode(),
            new PlayerJoinedMessage(9, "Fake").Encode(),
            new PlayerLeftMessage(1, "HealthyA", "Fake").Encode(),
            new KickNoticeMessage("Fake").Encode(),
            new ScoreboardSyncMessage([]).Encode(),
        ];

        foreach (byte[] packet in illegalFromClient)
        {
            var t = hub.CreateClient();
            using var offender = new ClientSession(t, TestHash, "RuleBreaker");
            offender.Connect("127.0.0.1", NetProtocol.DefaultPort);
            PumpAll(server, healthyA, healthyB, offender);
            Assert.Equal(3, server.PlayerCount);

            hub.InjectRawFromClient(t, packet);
            PumpAll(server, healthyA, healthyB, offender);

            Assert.False(t.IsConnected);
            Assert.Equal(2, server.PlayerCount);
        }

        AssertHealthyPairCanCommunicate(server, healthyA, healthyB, "Protocol violations isolated");
    }

    [Fact]
    public void NaNPayloadInAppMessage_DropsOnlyOffendingPeerWithoutCrashingServer()
    {
        var (hub, server, healthyA, healthyB) = CreateHealthyPair();
        using var _s = server;
        using var _a = healthyA;
        using var _b = healthyB;

        // M2-style handler decoding a Vector3 from a client's PlayerInput packet
        server.OnAppMessage = (playerId, type, payload) =>
        {
            if (type == MessageType.PlayerInput)
            {
                var reader = new NetBinaryReader(payload);
                _ = reader.ReadVector3();
            }
        };

        var attackerTransport = hub.CreateClient();
        using var attacker = new ClientSession(attackerTransport, TestHash, "NaNCheater");
        attacker.Connect("127.0.0.1", NetProtocol.DefaultPort);
        PumpAll(server, healthyA, healthyB, attacker);
        Assert.Equal(3, server.PlayerCount);

        // Craft raw PlayerInput packet carrying NaN in X
        byte[] nanPacket = new byte[1 + 12];
        nanPacket[0] = (byte)MessageType.PlayerInput;
        BinaryPrimitives.WriteSingleLittleEndian(nanPacket.AsSpan(1, 4), float.NaN);
        BinaryPrimitives.WriteSingleLittleEndian(nanPacket.AsSpan(5, 4), 1.0f);
        BinaryPrimitives.WriteSingleLittleEndian(nanPacket.AsSpan(9, 4), 2.0f);

        hub.InjectRawFromClient(attackerTransport, nanPacket, NetChannel.Unreliable);
        PumpAll(server, healthyA, healthyB, attacker);

        Assert.False(attackerTransport.IsConnected);
        Assert.Equal(2, server.PlayerCount);
        Assert.Contains(server.Diagnostics, d => d.Contains("Non-finite", StringComparison.OrdinalIgnoreCase));
        AssertHealthyPairCanCommunicate(server, healthyA, healthyB, "Unaffected by NaN payload");
    }

    [Fact]
    public void SeededRandomFuzzPackets_NeverCrashServerAndCapDiagnostics()
    {
        var (hub, server, healthyA, healthyB) = CreateHealthyPair();
        using var _s = server;
        using var _a = healthyA;
        using var _b = healthyB;

        var rng = new Random(20261212);

        for (int i = 0; i < 200; i++)
        {
            var t = hub.CreateClient();
            t.Connect("127.0.0.1", NetProtocol.DefaultPort);
            server.Poll();

            int len = rng.Next(0, 513);
            byte[] garbage = new byte[len];
            rng.NextBytes(garbage);

            hub.InjectRawFromClient(t, garbage, i % 2 == 0 ? NetChannel.Reliable : NetChannel.Unreliable);
            server.Poll();

            // Even if a random byte happened to equal ClientHello, the random body fails decoding or version check
            Assert.False(t.IsConnected);
            Assert.Equal(2, server.PlayerCount);
        }

        Assert.True(server.Diagnostics.Count <= 128);
        AssertHealthyPairCanCommunicate(server, healthyA, healthyB, "Survived 200 fuzz packets");
    }

    [Fact]
    public void ClientSession_SurvivesMalformedServerPacketsAndDisconnectsCleanly()
    {
        byte[][] badServerPackets =
        [
            [],
            [0xFF, 0x01],
            new byte[NetProtocol.MaxPacketBytes + 1],
            // Truncated ServerWelcome
            [(byte)MessageType.ServerWelcome, 1, 0],
            // Chat before handshake
            new ChatMessagePacket(0, "Server", "Too early", true).Encode(),
        ];

        foreach (byte[] bad in badServerPackets)
        {
            var hub = new InMemoryNetHub();
            hub.Server.Start(NetProtocol.DefaultPort, maxPeers: 4);

            var t = hub.CreateClient();
            using var client = new ClientSession(t, TestHash, "Victim");
            client.Connect("127.0.0.1", NetProtocol.DefaultPort);
            client.Poll(); // enters Handshaking
            Assert.Equal(ClientSessionState.Handshaking, client.State);

            hub.InjectRawFromServer(t, bad);
            client.Poll(); // must NEVER throw

            Assert.Equal(ClientSessionState.Disconnected, client.State);
            Assert.NotEmpty(client.Diagnostics);
            Assert.False(t.IsConnected);
        }
    }
}
