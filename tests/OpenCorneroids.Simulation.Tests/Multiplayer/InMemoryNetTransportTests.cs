using OpenCorneroids.Simulation.Multiplayer;

namespace OpenCorneroids.Simulation.Tests.Multiplayer;

public sealed class InMemoryNetTransportTests
{
    [Fact]
    public void StagedDelivery_RequiresPumpAndPreservesOrder()
    {
        var hub = new InMemoryNetHub(immediateDelivery: false);
        hub.Server.Start(NetProtocol.DefaultPort, maxPeers: 8);

        var client = hub.CreateClient();
        client.Connect("127.0.0.1", NetProtocol.DefaultPort);

        Assert.False(hub.Server.TryDequeueEvent(out _));
        Assert.False(client.TryDequeueEvent(out _));
        Assert.False(client.IsConnected);

        int delivered = hub.Pump();
        Assert.Equal(2, delivered);
        Assert.True(client.IsConnected);

        Assert.True(hub.Server.TryDequeueEvent(out var serverConn));
        Assert.Equal(NetEventKind.Connected, serverConn.Kind);
        Assert.True(client.TryDequeueEvent(out var clientConn));
        Assert.Equal(NetEventKind.Connected, clientConn.Kind);
        Assert.Equal(serverConn.PeerId, clientConn.PeerId);

        client.Send(new byte[] { 1, 2, 3 }, NetChannel.Reliable);
        client.Send(new byte[] { 4, 5 }, NetChannel.Unreliable);
        Assert.False(hub.Server.TryDequeueEvent(out _));

        Assert.Equal(2, hub.Pump());
        Assert.True(hub.Server.TryDequeueEvent(out var pkt1));
        Assert.Equal(new byte[] { 1, 2, 3 }, pkt1.Payload);
        Assert.Equal(NetChannel.Reliable, pkt1.Channel);

        Assert.True(hub.Server.TryDequeueEvent(out var pkt2));
        Assert.Equal(new byte[] { 4, 5 }, pkt2.Payload);
        Assert.Equal(NetChannel.Unreliable, pkt2.Channel);
    }

    [Fact]
    public void Connect_FailsCleanlyWhenServerStoppedOrPortMismatched()
    {
        var hub = new InMemoryNetHub(immediateDelivery: true);
        var c1 = hub.CreateClient();
        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);

        Assert.False(c1.IsConnected);
        Assert.True(c1.TryDequeueEvent(out var ev1));
        Assert.Equal(NetEventKind.Disconnected, ev1.Kind);

        hub.Server.Start(NetProtocol.DefaultPort, maxPeers: 4);
        var c2 = hub.CreateClient();
        c2.Connect("127.0.0.1", NetProtocol.DefaultPort + 1);

        Assert.False(c2.IsConnected);
        Assert.True(c2.TryDequeueEvent(out var ev2));
        Assert.Equal(NetEventKind.Disconnected, ev2.Kind);
    }

    [Fact]
    public void FaultInjection_DropNextAndForceDisconnectAndRawInjectWork()
    {
        var hub = new InMemoryNetHub(immediateDelivery: true);
        hub.Server.Start(NetProtocol.DefaultPort, maxPeers: 4);

        var client = hub.CreateClient();
        client.Connect("127.0.0.1", NetProtocol.DefaultPort);
        Assert.True(hub.Server.TryDequeueEvent(out _));
        Assert.True(client.TryDequeueEvent(out _));

        // DropNext drops client->server packet
        hub.DropNext(1);
        client.Send(new byte[] { 9 }, NetChannel.Unreliable);
        Assert.False(hub.Server.TryDequeueEvent(out _));
        Assert.Equal(1, hub.DroppedPacketCount);

        // Next packet goes through
        client.Send(new byte[] { 10 }, NetChannel.Reliable);
        Assert.True(hub.Server.TryDequeueEvent(out var received));
        Assert.Equal(new byte[] { 10 }, received.Payload);

        // Raw injection bypasses drop counters
        hub.DropNext(1);
        hub.InjectRawFromClient(client, [0xDE, 0xAD]);
        Assert.True(hub.Server.TryDequeueEvent(out var injected));
        Assert.Equal(new byte[] { 0xDE, 0xAD }, injected.Payload);

        // ForceDisconnect notifies both sides
        hub.ForceDisconnect(client, "Link severed");
        Assert.False(client.IsConnected);
        Assert.True(hub.Server.TryDequeueEvent(out var sDisc));
        Assert.Equal(NetEventKind.Disconnected, sDisc.Kind);
        Assert.Equal("Link severed", sDisc.Reason);
        Assert.True(client.TryDequeueEvent(out var cDisc));
        Assert.Equal(NetEventKind.Disconnected, cDisc.Kind);
        Assert.Equal("Link severed", cDisc.Reason);
    }

    [Fact]
    public void ServerStop_DisconnectsAllActiveClients()
    {
        var hub = new InMemoryNetHub(immediateDelivery: true);
        hub.Server.Start(NetProtocol.DefaultPort, maxPeers: 4);

        var c1 = hub.CreateClient();
        var c2 = hub.CreateClient();
        c1.Connect("127.0.0.1", NetProtocol.DefaultPort);
        c2.Connect("127.0.0.1", NetProtocol.DefaultPort);
        while (c1.TryDequeueEvent(out _)) { }
        while (c2.TryDequeueEvent(out _)) { }

        hub.Server.Stop();

        Assert.False(hub.Server.IsListening);
        Assert.False(c1.IsConnected);
        Assert.False(c2.IsConnected);
        Assert.True(c1.TryDequeueEvent(out var e1) && e1.Kind == NetEventKind.Disconnected);
        Assert.True(c2.TryDequeueEvent(out var e2) && e2.Kind == NetEventKind.Disconnected);
    }
}
