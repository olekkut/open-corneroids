// Ours: deterministic in-memory multiplayer transport hub with fault injection for unit and fuzz testing.

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>
/// Deterministic in-memory network switch connecting one <see cref="InMemoryServerTransport"/> and any number of
/// <see cref="InMemoryClientTransport"/> instances. Supports immediate delivery or staged <see cref="Pump"/> delivery
/// plus raw-packet injection, packet drops, and abrupt disconnect simulation.
/// </summary>
public sealed class InMemoryNetHub
{
    readonly record struct StagedDelivery(
        bool ToServer,
        InMemoryClientTransport? TargetClient,
        NetTransportEvent Event,
        bool? SetClientConnected);

    sealed class PeerLink
    {
        public required int PeerId { get; init; }
        public required InMemoryClientTransport Client { get; init; }
        public bool Active { get; set; } = true;
        public int DropNextFromClient;
        public int DropNextFromServer;
    }

    readonly Dictionary<int, PeerLink> _activeLinks = new();
    readonly Dictionary<int, InMemoryClientTransport> _knownClientsByPeerId = new();
    readonly Queue<StagedDelivery> _transit = new();

    int _nextPeerId = 1;
    int _dropNextGlobal;
    int _droppedPacketCount;

    public InMemoryNetHub(bool immediateDelivery = true)
    {
        ImmediateDelivery = immediateDelivery;
        Server = new InMemoryServerTransport(this);
    }

    /// <summary>
    /// When true (default), events and packets enter destination inboxes immediately.
    /// When false, events stage in transit queues until <see cref="Pump"/> is called.
    /// </summary>
    public bool ImmediateDelivery { get; set; }

    /// <summary>The server transport attached to this hub.</summary>
    public InMemoryServerTransport Server { get; }

    /// <summary>Number of data packets dropped by fault-injection rules so far.</summary>
    public int DroppedPacketCount => _droppedPacketCount;

    /// <summary>Number of staged events waiting for <see cref="Pump"/>.</summary>
    public int PendingTransitCount => _transit.Count;

    /// <summary>Creates a new client transport wired to this hub.</summary>
    public InMemoryClientTransport CreateClient() => new(this);

    /// <summary>Delivers all staged transit events in strict FIFO order and returns how many were delivered.</summary>
    public int Pump()
    {
        int delivered = 0;
        while (_transit.Count > 0)
        {
            DeliverNow(_transit.Dequeue());
            delivered++;
        }
        return delivered;
    }

    /// <summary>Drops the next <paramref name="count"/> data packets sent in either direction.</summary>
    public void DropNext(int count = 1)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), count, "Drop count cannot be negative.");
        _dropNextGlobal += count;
    }

    /// <summary>Drops the next <paramref name="count"/> data packets sent by <paramref name="peerId"/>.</summary>
    public void DropNextFromClient(int peerId, int count = 1)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), count, "Drop count cannot be negative.");
        if (_activeLinks.TryGetValue(peerId, out var link))
            link.DropNextFromClient += count;
    }

    /// <summary>Drops the next <paramref name="count"/> data packets sent by <paramref name="client"/>.</summary>
    public void DropNextFromClient(InMemoryClientTransport client, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(client);
        DropNextFromClient(client.PeerId, count);
    }

    /// <summary>Drops the next <paramref name="count"/> data packets sent by the server to <paramref name="peerId"/>.</summary>
    public void DropNextFromServer(int peerId, int count = 1)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), count, "Drop count cannot be negative.");
        if (_activeLinks.TryGetValue(peerId, out var link))
            link.DropNextFromServer += count;
    }

    /// <summary>Drops the next <paramref name="count"/> data packets sent by the server to <paramref name="client"/>.</summary>
    public void DropNextFromServer(InMemoryClientTransport client, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(client);
        DropNextFromServer(client.PeerId, count);
    }

    /// <summary>
    /// Fault-injection helper: injects arbitrary raw bytes into the server inbox as if sent by <paramref name="peerId"/>,
    /// bypassing normal client encoding and drop rules.
    /// </summary>
    public void InjectRawFromClient(int peerId, byte[] rawPacket, NetChannel channel = NetChannel.Reliable)
    {
        ArgumentNullException.ThrowIfNull(rawPacket);
        byte[] copy = rawPacket.Length == 0 ? [] : (byte[])rawPacket.Clone();
        EnqueueDelivery(new StagedDelivery(
            ToServer: true,
            TargetClient: null,
            Event: NetTransportEvent.Data(peerId, channel, copy),
            SetClientConnected: null));
    }

    /// <summary>Fault-injection helper: injects arbitrary raw bytes from <paramref name="client"/> to the server.</summary>
    public void InjectRawFromClient(InMemoryClientTransport client, byte[] rawPacket, NetChannel channel = NetChannel.Reliable)
    {
        ArgumentNullException.ThrowIfNull(client);
        InjectRawFromClient(client.PeerId, rawPacket, channel);
    }

    /// <summary>
    /// Fault-injection helper: injects arbitrary raw bytes into client <paramref name="peerId"/>'s inbox
    /// as if sent by the server.
    /// </summary>
    public void InjectRawFromServer(int peerId, byte[] rawPacket, NetChannel channel = NetChannel.Reliable)
    {
        ArgumentNullException.ThrowIfNull(rawPacket);
        if (!_knownClientsByPeerId.TryGetValue(peerId, out var client))
            throw new InvalidOperationException($"No client known for peer id {peerId}.");
        InjectRawFromServer(client, rawPacket, channel);
    }

    /// <summary>Fault-injection helper: injects arbitrary raw bytes into <paramref name="client"/>'s inbox.</summary>
    public void InjectRawFromServer(InMemoryClientTransport client, byte[] rawPacket, NetChannel channel = NetChannel.Reliable)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(rawPacket);
        byte[] copy = rawPacket.Length == 0 ? [] : (byte[])rawPacket.Clone();
        EnqueueDelivery(new StagedDelivery(
            ToServer: false,
            TargetClient: client,
            Event: NetTransportEvent.Data(client.PeerId, channel, copy),
            SetClientConnected: null));
    }

    /// <summary>
    /// Fault-injection helper: abruptly drops the connection for <paramref name="peerId"/> and delivers
    /// <see cref="NetEventKind.Disconnected"/> to both server and client.
    /// </summary>
    public void ForceDisconnect(int peerId, string reason = "Connection lost")
    {
        if (!_activeLinks.Remove(peerId, out var link) || !link.Active)
            return;

        link.Active = false;
        EnqueueDelivery(new StagedDelivery(
            ToServer: true,
            TargetClient: null,
            Event: NetTransportEvent.Disconnected(peerId, reason),
            SetClientConnected: null));
        EnqueueDelivery(new StagedDelivery(
            ToServer: false,
            TargetClient: link.Client,
            Event: NetTransportEvent.Disconnected(peerId, reason),
            SetClientConnected: false));
    }

    /// <summary>Fault-injection helper: abruptly disconnects <paramref name="client"/> from the server.</summary>
    public void ForceDisconnect(InMemoryClientTransport client, string reason = "Connection lost")
    {
        ArgumentNullException.ThrowIfNull(client);
        ForceDisconnect(client.PeerId, reason);
    }

    internal void ConnectClient(InMemoryClientTransport client, string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Host must not be empty.", nameof(host));
        if (port is < 1 or > NetProtocol.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port), port, $"Port must be between 1 and {NetProtocol.MaxPort}.");

        foreach (var existing in _activeLinks.Values)
        {
            if (existing.Active && ReferenceEquals(existing.Client, client))
                throw new InvalidOperationException("Client transport already has an active or pending connection.");
        }

        if (!Server.IsListening || Server.Port != port)
        {
            EnqueueDelivery(new StagedDelivery(
                ToServer: false,
                TargetClient: client,
                Event: NetTransportEvent.Disconnected(0, "Connection refused"),
                SetClientConnected: false));
            return;
        }

        if (_activeLinks.Count >= Server.MaxPeers)
        {
            EnqueueDelivery(new StagedDelivery(
                ToServer: false,
                TargetClient: client,
                Event: NetTransportEvent.Disconnected(0, "Server peer limit reached"),
                SetClientConnected: false));
            return;
        }

        int peerId = _nextPeerId++;
        var link = new PeerLink { PeerId = peerId, Client = client, Active = true };
        _activeLinks[peerId] = link;
        _knownClientsByPeerId[peerId] = client;
        client.AssignPeerId(peerId);

        EnqueueDelivery(new StagedDelivery(
            ToServer: true,
            TargetClient: null,
            Event: NetTransportEvent.Connected(peerId),
            SetClientConnected: null));

        EnqueueDelivery(new StagedDelivery(
            ToServer: false,
            TargetClient: client,
            Event: NetTransportEvent.Connected(peerId),
            SetClientConnected: true));
    }

    internal void SendFromClient(InMemoryClientTransport client, ReadOnlySpan<byte> data, NetChannel channel)
    {
        if (!_activeLinks.TryGetValue(client.PeerId, out var link) || !link.Active)
            return;

        if (ShouldDrop(ref link.DropNextFromClient))
            return;

        byte[] copy = data.IsEmpty ? [] : data.ToArray();
        EnqueueDelivery(new StagedDelivery(
            ToServer: true,
            TargetClient: null,
            Event: NetTransportEvent.Data(link.PeerId, channel, copy),
            SetClientConnected: null));
    }

    internal void SendFromServer(int peerId, ReadOnlySpan<byte> data, NetChannel channel)
    {
        if (!Server.IsListening || !_activeLinks.TryGetValue(peerId, out var link) || !link.Active)
            return;

        if (ShouldDrop(ref link.DropNextFromServer))
            return;

        byte[] copy = data.IsEmpty ? [] : data.ToArray();
        EnqueueDelivery(new StagedDelivery(
            ToServer: false,
            TargetClient: link.Client,
            Event: NetTransportEvent.Data(peerId, channel, copy),
            SetClientConnected: null));
    }

    internal void DisconnectFromClient(InMemoryClientTransport client, string reason)
    {
        int peerId = client.PeerId;
        client.SetConnectedState(false);

        if (!_activeLinks.Remove(peerId, out var link) || !link.Active)
            return;

        link.Active = false;
        EnqueueDelivery(new StagedDelivery(
            ToServer: true,
            TargetClient: null,
            Event: NetTransportEvent.Disconnected(peerId, reason),
            SetClientConnected: null));
    }

    internal void DisconnectFromServer(int peerId, string reason)
    {
        if (!_activeLinks.Remove(peerId, out var link) || !link.Active)
            return;

        link.Active = false;
        EnqueueDelivery(new StagedDelivery(
            ToServer: false,
            TargetClient: link.Client,
            Event: NetTransportEvent.Disconnected(peerId, reason),
            SetClientConnected: false));
    }

    internal void StopServer()
    {
        if (_activeLinks.Count == 0)
            return;

        var links = _activeLinks.Values.OrderBy(l => l.PeerId).ToList();
        _activeLinks.Clear();

        foreach (var link in links)
        {
            if (!link.Active) continue;
            link.Active = false;
            EnqueueDelivery(new StagedDelivery(
                ToServer: false,
                TargetClient: link.Client,
                Event: NetTransportEvent.Disconnected(link.PeerId, "Server stopped"),
                SetClientConnected: false));
        }
    }

    bool ShouldDrop(ref int perLinkCounter)
    {
        if (perLinkCounter > 0)
        {
            perLinkCounter--;
            _droppedPacketCount++;
            return true;
        }

        if (_dropNextGlobal > 0)
        {
            _dropNextGlobal--;
            _droppedPacketCount++;
            return true;
        }

        return false;
    }

    void EnqueueDelivery(StagedDelivery delivery)
    {
        if (ImmediateDelivery)
            DeliverNow(delivery);
        else
            _transit.Enqueue(delivery);
    }

    void DeliverNow(StagedDelivery delivery)
    {
        if (delivery.ToServer)
        {
            Server.EnqueueEvent(delivery.Event);
            return;
        }

        if (delivery.TargetClient is not null)
        {
            if (delivery.SetClientConnected == true)
            {
                bool stillActive = _activeLinks.TryGetValue(delivery.Event.PeerId, out var link) && link.Active;
                if (!stillActive)
                    return;
                delivery.TargetClient.SetConnectedState(true);
            }
            else if (delivery.SetClientConnected == false)
            {
                delivery.TargetClient.SetConnectedState(false);
            }

            delivery.TargetClient.EnqueueEvent(delivery.Event);
        }
    }
}

/// <summary>In-memory <see cref="INetServerTransport"/> attached to an <see cref="InMemoryNetHub"/>.</summary>
public sealed class InMemoryServerTransport : INetServerTransport
{
    readonly InMemoryNetHub _hub;
    readonly Queue<NetTransportEvent> _inbox = new();
    bool _disposed;

    internal InMemoryServerTransport(InMemoryNetHub hub)
    {
        _hub = hub;
    }

    public bool IsListening { get; private set; }

    public int Port { get; private set; }

    internal int MaxPeers { get; private set; }

    public void Start(int port, int maxPeers)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsListening)
            throw new InvalidOperationException("Server transport is already listening.");
        if (port is < 1 or > NetProtocol.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port), port, $"Port must be between 1 and {NetProtocol.MaxPort}.");
        if (maxPeers < 1)
            throw new ArgumentOutOfRangeException(nameof(maxPeers), maxPeers, "MaxPeers must be at least 1.");

        Port = port;
        MaxPeers = maxPeers;
        IsListening = true;
    }

    public void Stop()
    {
        if (!IsListening) return;
        IsListening = false;
        Port = 0;
        MaxPeers = 0;
        _hub.StopServer();
    }

    public bool TryDequeueEvent(out NetTransportEvent ev)
    {
        if (_inbox.Count > 0)
        {
            ev = _inbox.Dequeue();
            return true;
        }

        ev = default;
        return false;
    }

    public void Send(int peerId, ReadOnlySpan<byte> data, NetChannel channel)
    {
        if (_disposed || !IsListening) return;
        _hub.SendFromServer(peerId, data, channel);
    }

    public void DisconnectPeer(int peerId, string reason)
    {
        if (_disposed) return;
        _hub.DisconnectFromServer(peerId, reason ?? string.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _inbox.Clear();
        _disposed = true;
    }

    internal void EnqueueEvent(NetTransportEvent ev)
    {
        if (!_disposed)
            _inbox.Enqueue(ev);
    }
}

/// <summary>In-memory <see cref="INetClientTransport"/> attached to an <see cref="InMemoryNetHub"/>.</summary>
public sealed class InMemoryClientTransport : INetClientTransport
{
    readonly InMemoryNetHub _hub;
    readonly Queue<NetTransportEvent> _inbox = new();
    bool _disposed;

    internal InMemoryClientTransport(InMemoryNetHub hub)
    {
        _hub = hub;
    }

    /// <summary>Peer identifier assigned by the hub for the most recent connection attempt.</summary>
    public int PeerId { get; private set; }

    public bool IsConnected { get; private set; }

    public void Connect(string host, int port)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsConnected)
            throw new InvalidOperationException("Client transport is already connected.");
        _hub.ConnectClient(this, host, port);
    }

    public void Disconnect(string reason)
    {
        if (_disposed) return;
        _hub.DisconnectFromClient(this, reason ?? string.Empty);
    }

    public bool TryDequeueEvent(out NetTransportEvent ev)
    {
        if (_inbox.Count > 0)
        {
            ev = _inbox.Dequeue();
            return true;
        }

        ev = default;
        return false;
    }

    public void Send(ReadOnlySpan<byte> data, NetChannel channel)
    {
        if (_disposed || !IsConnected) return;
        _hub.SendFromClient(this, data, channel);
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (IsConnected)
            Disconnect("Disposed");
        _inbox.Clear();
        _disposed = true;
    }

    internal void AssignPeerId(int peerId) => PeerId = peerId;

    internal void SetConnectedState(bool connected) => IsConnected = connected;

    internal void EnqueueEvent(NetTransportEvent ev)
    {
        if (!_disposed)
            _inbox.Enqueue(ev);
    }
}
