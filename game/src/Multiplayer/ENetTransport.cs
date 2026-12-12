// Ours: Godot 4.8 ENet server and client transports implementing OpenCorneroids.Simulation.Multiplayer abstractions.

using Godot;
using OpenCorneroids.Simulation.Multiplayer;

namespace OpenCorneroids.Game.Multiplayer;

/// <summary>
/// Shared ENet channel and flag helpers for <see cref="ENetServerTransport"/> and <see cref="ENetClientTransport"/>.
/// Channel 0 carries reliable ordered session/world traffic; channel 1 carries unsequenced unreliable updates.
/// </summary>
internal static class ENetTransportCodec
{
    public const int ChannelCount = 2;
    public const int MaxEnetPeers = 4095;
    public const int MaxEventsPerPoll = 4096;

    public static (int ChannelIndex, int Flags) EncodeChannel(NetChannel channel) => channel switch
    {
        NetChannel.Unreliable => ((int)NetChannel.Unreliable, (int)ENetPacketPeer.FlagUnsequenced),
        _ => ((int)NetChannel.Reliable, (int)ENetPacketPeer.FlagReliable),
    };

    public static NetChannel DecodeChannel(int channelIndex) =>
        channelIndex == (int)NetChannel.Unreliable ? NetChannel.Unreliable : NetChannel.Reliable;

    public static void DrainQueuedPackets(ENetPacketPeer peer)
    {
        if (!GodotObject.IsInstanceValid(peer)) return;
        int remaining = peer.GetAvailablePacketCount();
        for (int i = 0; i < remaining; i++)
            _ = peer.GetPacket();
    }

    public static void DisposeObjectSafely(GodotObject? obj)
    {
        if (obj is not null && GodotObject.IsInstanceValid(obj))
            obj.Dispose();
    }
}

/// <summary>
/// Godot 4.8 <see cref="ENetConnection"/> implementation of <see cref="INetServerTransport"/>.
/// Assigns stable positive integer peer IDs, enforces <see cref="NetProtocol.MaxPacketBytes"/> defensively on receive,
/// and destroys/disposes all native ENet resources deterministically on <see cref="Stop"/> and <see cref="Dispose"/>.
/// </summary>
public sealed class ENetServerTransport : INetServerTransport
{
    readonly string _bindAddress;
    readonly Queue<NetTransportEvent> _events = new();
    readonly Dictionary<int, ENetPacketPeer> _peersById = new();
    readonly Dictionary<ulong, int> _peerIdByInstance = new();
    readonly Dictionary<ulong, ENetPacketPeer> _disconnectingPeers = new();

    ENetConnection? _host;
    int _nextPeerId = 1;
    bool _disposed;

    public ENetServerTransport(string bindAddress = "0.0.0.0")
    {
        if (string.IsNullOrWhiteSpace(bindAddress))
            throw new ArgumentException("Bind address must not be empty.", nameof(bindAddress));
        _bindAddress = bindAddress.Trim();
    }

    /// <summary>IP address or bind wildcard configured for this server socket.</summary>
    public string BindAddress => _bindAddress;

    /// <inheritdoc />
    public bool IsListening { get; private set; }

    /// <inheritdoc />
    public int Port { get; private set; }

    /// <summary>Number of currently tracked active ENet peers.</summary>
    public int ConnectedPeerCount => _peersById.Count;

    /// <inheritdoc />
    public void Start(int port, int maxPeers)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsListening)
            throw new InvalidOperationException("ENet server transport is already listening.");
        if (port is < 1 or > NetProtocol.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port), port, $"Port must be between 1 and {NetProtocol.MaxPort}.");
        if (maxPeers < 1)
            throw new ArgumentOutOfRangeException(nameof(maxPeers), maxPeers, "MaxPeers must be at least 1.");

        int clampedPeers = Math.Min(maxPeers, ENetTransportCodec.MaxEnetPeers);
        var host = new ENetConnection();
        Error err = host.CreateHostBound(_bindAddress, port, clampedPeers, ENetTransportCodec.ChannelCount);
        if (err != Error.Ok)
        {
            host.Dispose();
            throw new InvalidOperationException($"Failed to start ENet server on {_bindAddress}:{port} ({err}).");
        }

        _host = host;
        int localPort = host.GetLocalPort();
        Port = localPort > 0 ? localPort : port;
        IsListening = true;
    }

    /// <inheritdoc />
    public void Stop()
    {
        IsListening = false;
        Port = 0;

        if (_host is { } host && GodotObject.IsInstanceValid(host))
        {
            // Flush any already-queued reliable notices (such as KickNotice) before disconnecting peers.
            host.Flush();

            foreach (var peer in _peersById.Values)
            {
                if (GodotObject.IsInstanceValid(peer) && peer.IsActive())
                    peer.PeerDisconnectNow(0);
            }

            foreach (var peer in _disconnectingPeers.Values)
            {
                if (GodotObject.IsInstanceValid(peer) && peer.IsActive())
                    peer.PeerDisconnectNow(0);
            }

            host.Flush();
            host.Destroy();
            host.Dispose();
        }

        _host = null;
        DisposeTrackedPeers();
        _events.Clear();
    }

    /// <inheritdoc />
    public void Poll()
    {
        if (_disposed || !IsListening || _host is null || !GodotObject.IsInstanceValid(_host))
            return;

        for (int i = 0; i < ENetTransportCodec.MaxEventsPerPoll; i++)
        {
            if (!IsListening || _host is null || !GodotObject.IsInstanceValid(_host))
                break;

            using var result = _host.Service(0);
            if (result.Count == 0)
                break;

            var eventType = (ENetConnection.EventType)result[0].AsInt64();
            if (eventType == ENetConnection.EventType.None)
                break;

            if (eventType == ENetConnection.EventType.Error)
            {
                GD.PushWarning("ENet server host reported a service error.");
                break;
            }

            var peer = result.Count > 1 ? result[1].AsGodotObject() as ENetPacketPeer : null;
            int channelIndex = result.Count > 3 ? result[3].AsInt32() : 0;

            switch (eventType)
            {
                case ENetConnection.EventType.Connect:
                    HandleConnect(peer);
                    break;

                case ENetConnection.EventType.Disconnect:
                    HandleDisconnect(peer);
                    break;

                case ENetConnection.EventType.Receive:
                    HandleReceive(peer, channelIndex);
                    break;
            }
        }
    }

    /// <inheritdoc />
    public bool TryDequeueEvent(out NetTransportEvent ev)
    {
        if (_events.Count > 0)
        {
            ev = _events.Dequeue();
            return true;
        }

        ev = default;
        return false;
    }

    /// <inheritdoc />
    public void Send(int peerId, ReadOnlySpan<byte> data, NetChannel channel)
    {
        if (_disposed || !IsListening || _host is null || !GodotObject.IsInstanceValid(_host))
            return;
        if (!_peersById.TryGetValue(peerId, out var peer))
            return;
        if (!GodotObject.IsInstanceValid(peer) || !peer.IsActive())
            return;
        if (data.Length > NetProtocol.MaxPacketBytes)
        {
            GD.PushWarning($"ENet server refused to send oversized packet ({data.Length} bytes) to peer {peerId}.");
            return;
        }

        var (channelIndex, flags) = ENetTransportCodec.EncodeChannel(channel);
        Error err = peer.Send(channelIndex, data, flags);
        if (err != Error.Ok)
        {
            GD.PushWarning($"ENet server failed to queue packet to peer {peerId} ({err}).");
            return;
        }

        _host.Flush();
    }

    /// <inheritdoc />
    public void DisconnectPeer(int peerId, string reason)
    {
        if (_disposed || !_peersById.Remove(peerId, out var peer))
            return;

        if (!GodotObject.IsInstanceValid(peer))
            return;

        ulong instanceId = peer.GetInstanceId();
        _peerIdByInstance.Remove(instanceId);

        if (peer.IsActive())
        {
            // PeerDisconnectLater lets already-queued reliable packets (e.g. ServerReject or KickNotice) flush first.
            peer.PeerDisconnectLater(0);
            _disconnectingPeers[instanceId] = peer;
            if (_host is not null && GodotObject.IsInstanceValid(_host))
                _host.Flush();
        }
        else
        {
            peer.Dispose();
        }
    }

    /// <summary>Flushes any queued outgoing packets to connected peers immediately.</summary>
    public void Flush()
    {
        if (!_disposed && IsListening && _host is not null && GodotObject.IsInstanceValid(_host))
            _host.Flush();
    }

    /// <summary>Gets the remote IP address and UDP port for an active <paramref name="peerId"/>, if connected.</summary>
    public bool TryGetPeerEndpoint(int peerId, out string address, out int port)
    {
        if (_peersById.TryGetValue(peerId, out var peer) && GodotObject.IsInstanceValid(peer) && peer.IsActive())
        {
            address = peer.GetRemoteAddress();
            port = peer.GetRemotePort();
            return true;
        }

        address = string.Empty;
        port = 0;
        return false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }

    void HandleConnect(ENetPacketPeer? peer)
    {
        if (peer is null || !GodotObject.IsInstanceValid(peer))
            return;

        ulong instanceId = peer.GetInstanceId();
        if (_peerIdByInstance.ContainsKey(instanceId))
            return;

        if (_disconnectingPeers.Remove(instanceId, out var stale) && !ReferenceEquals(stale, peer))
            ENetTransportCodec.DisposeObjectSafely(stale);

        int peerId = AllocatePeerId();
        _peersById[peerId] = peer;
        _peerIdByInstance[instanceId] = peerId;
        _events.Enqueue(NetTransportEvent.Connected(peerId));
    }

    void HandleDisconnect(ENetPacketPeer? peer)
    {
        if (peer is null || !GodotObject.IsInstanceValid(peer))
            return;

        ulong instanceId = peer.GetInstanceId();

        if (_disconnectingPeers.Remove(instanceId, out var closingPeer))
        {
            ENetTransportCodec.DrainQueuedPackets(peer);
            ENetTransportCodec.DisposeObjectSafely(closingPeer);
            if (!ReferenceEquals(closingPeer, peer))
                ENetTransportCodec.DisposeObjectSafely(peer);
            return;
        }

        if (_peerIdByInstance.Remove(instanceId, out int peerId))
        {
            ENetTransportCodec.DrainQueuedPackets(peer);
            if (_peersById.Remove(peerId, out var trackedPeer))
                ENetTransportCodec.DisposeObjectSafely(trackedPeer);
            if (!ReferenceEquals(trackedPeer, peer))
                ENetTransportCodec.DisposeObjectSafely(peer);

            _events.Enqueue(NetTransportEvent.Disconnected(peerId, "Disconnected"));
            return;
        }

        ENetTransportCodec.DisposeObjectSafely(peer);
    }

    void HandleReceive(ENetPacketPeer? peer, int channelIndex)
    {
        if (peer is null || !GodotObject.IsInstanceValid(peer))
            return;

        ulong instanceId = peer.GetInstanceId();
        if (!_peerIdByInstance.TryGetValue(instanceId, out int peerId))
        {
            ENetTransportCodec.DrainQueuedPackets(peer);
            return;
        }

        NetChannel netChannel = ENetTransportCodec.DecodeChannel(channelIndex);
        while (peer.GetAvailablePacketCount() > 0)
        {
            byte[] packet = peer.GetPacket();
            if (peer.GetPacketError() != Error.Ok)
                continue;

            if (packet.Length > NetProtocol.MaxPacketBytes)
            {
                GD.PushWarning($"ENet server dropped oversized packet ({packet.Length} bytes) from peer {peerId}.");
                DropPeerForOversizedPacket(peerId, instanceId, peer);
                return;
            }

            _events.Enqueue(NetTransportEvent.Data(peerId, netChannel, packet));
        }
    }

    void DropPeerForOversizedPacket(int peerId, ulong instanceId, ENetPacketPeer peer)
    {
        ENetTransportCodec.DrainQueuedPackets(peer);
        _peerIdByInstance.Remove(instanceId);
        _peersById.Remove(peerId, out var trackedPeer);

        if (peer.IsActive())
        {
            peer.PeerDisconnectNow(0);
            if (_host is not null && GodotObject.IsInstanceValid(_host))
                _host.Flush();
        }

        ENetTransportCodec.DisposeObjectSafely(trackedPeer);
        if (!ReferenceEquals(trackedPeer, peer))
            ENetTransportCodec.DisposeObjectSafely(peer);

        _events.Enqueue(NetTransportEvent.Disconnected(peerId, "Packet exceeded maximum size"));
    }

    int AllocatePeerId()
    {
        int candidate = _nextPeerId++;
        if (_nextPeerId <= 0)
            _nextPeerId = 1;
        while (_peersById.ContainsKey(candidate))
        {
            candidate = _nextPeerId++;
            if (_nextPeerId <= 0)
                _nextPeerId = 1;
        }
        return candidate;
    }

    void DisposeTrackedPeers()
    {
        foreach (var peer in _peersById.Values)
            ENetTransportCodec.DisposeObjectSafely(peer);
        foreach (var peer in _disconnectingPeers.Values)
            ENetTransportCodec.DisposeObjectSafely(peer);

        _peersById.Clear();
        _peerIdByInstance.Clear();
        _disconnectingPeers.Clear();
    }
}

/// <summary>
/// Godot 4.8 <see cref="ENetConnection"/> implementation of <see cref="INetClientTransport"/>.
/// Enforces <see cref="NetProtocol.MaxPacketBytes"/> defensively on receive and cleans up all native ENet objects
/// deterministically on <see cref="Disconnect"/> and <see cref="Dispose"/>.
/// </summary>
public sealed class ENetClientTransport : INetClientTransport
{
    const int ServerPeerId = 1;

    readonly Queue<NetTransportEvent> _events = new();
    ENetConnection? _host;
    ENetPacketPeer? _serverPeer;
    bool _connecting;
    bool _disposed;

    /// <inheritdoc />
    public bool IsConnected { get; private set; }

    /// <summary>True while an asynchronous ENet connection handshake to the remote host is in progress.</summary>
    public bool IsConnecting => _connecting;

    /// <inheritdoc />
    public void Connect(string host, int port)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsConnected || _connecting)
            throw new InvalidOperationException("ENet client transport already has an active or pending connection.");
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Host must not be empty.", nameof(host));
        if (port is < 1 or > NetProtocol.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port), port, $"Port must be between 1 and {NetProtocol.MaxPort}.");

        TearDownHost();

        var connection = new ENetConnection();
        Error err = connection.CreateHost(maxPeers: 1, maxChannels: ENetTransportCodec.ChannelCount);
        if (err != Error.Ok)
        {
            connection.Dispose();
            throw new InvalidOperationException($"Failed to create ENet client host ({err}).");
        }

        string trimmedHost = host.Trim();
        ENetPacketPeer? peer = connection.ConnectToHost(trimmedHost, port, ENetTransportCodec.ChannelCount);
        if (peer is null || !GodotObject.IsInstanceValid(peer))
        {
            connection.Destroy();
            connection.Dispose();
            _events.Enqueue(NetTransportEvent.Disconnected(ServerPeerId, $"Unable to connect to {trimmedHost}:{port}"));
            return;
        }

        _host = connection;
        _serverPeer = peer;
        _connecting = true;
        IsConnected = false;
        _host.Flush();
    }

    /// <inheritdoc />
    public void Disconnect(string reason)
    {
        if (_disposed) return;

        if (_host is { } host && GodotObject.IsInstanceValid(host))
        {
            // Flush any queued reliable outgoing packets before sending the immediate disconnect notification.
            host.Flush();
            if (_serverPeer is { } peer && GodotObject.IsInstanceValid(peer) && peer.IsActive())
                peer.PeerDisconnectNow(0);
            host.Flush();
        }

        TearDownHost();
    }

    /// <inheritdoc />
    public void Poll()
    {
        if (_disposed || _host is null || !GodotObject.IsInstanceValid(_host))
            return;

        for (int i = 0; i < ENetTransportCodec.MaxEventsPerPoll; i++)
        {
            if (_host is null || !GodotObject.IsInstanceValid(_host))
                break;

            using var result = _host.Service(0);
            if (result.Count == 0)
                break;

            var eventType = (ENetConnection.EventType)result[0].AsInt64();
            if (eventType == ENetConnection.EventType.None)
                break;

            if (eventType == ENetConnection.EventType.Error)
            {
                GD.PushWarning("ENet client host reported a service error.");
                TearDownHost();
                _events.Enqueue(NetTransportEvent.Disconnected(ServerPeerId, "Network transport error"));
                break;
            }

            var evPeer = result.Count > 1 ? result[1].AsGodotObject() as ENetPacketPeer : null;
            int channelIndex = result.Count > 3 ? result[3].AsInt32() : 0;

            switch (eventType)
            {
                case ENetConnection.EventType.Connect:
                    HandleConnect(evPeer);
                    break;

                case ENetConnection.EventType.Disconnect:
                    HandleDisconnect(evPeer);
                    return;

                case ENetConnection.EventType.Receive:
                    if (!HandleReceive(evPeer, channelIndex))
                        return;
                    break;
            }
        }
    }

    /// <inheritdoc />
    public bool TryDequeueEvent(out NetTransportEvent ev)
    {
        if (_events.Count > 0)
        {
            ev = _events.Dequeue();
            return true;
        }

        ev = default;
        return false;
    }

    /// <inheritdoc />
    public void Send(ReadOnlySpan<byte> data, NetChannel channel)
    {
        if (_disposed || !IsConnected || _host is null || _serverPeer is null)
            return;
        if (!GodotObject.IsInstanceValid(_host) || !GodotObject.IsInstanceValid(_serverPeer) || !_serverPeer.IsActive())
            return;
        if (data.Length > NetProtocol.MaxPacketBytes)
        {
            GD.PushWarning($"ENet client refused to send oversized packet ({data.Length} bytes).");
            return;
        }

        var (channelIndex, flags) = ENetTransportCodec.EncodeChannel(channel);
        Error err = _serverPeer.Send(channelIndex, data, flags);
        if (err != Error.Ok)
        {
            GD.PushWarning($"ENet client failed to queue packet ({err}).");
            return;
        }

        _host.Flush();
    }

    /// <summary>Flushes any queued outgoing packets to the server immediately.</summary>
    public void Flush()
    {
        if (!_disposed && _host is not null && GodotObject.IsInstanceValid(_host))
            _host.Flush();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        Disconnect("Disposed");
        _events.Clear();
        _disposed = true;
    }

    void HandleConnect(ENetPacketPeer? evPeer)
    {
        if (evPeer is not null && GodotObject.IsInstanceValid(evPeer) && !ReferenceEquals(evPeer, _serverPeer))
        {
            ENetTransportCodec.DisposeObjectSafely(_serverPeer);
            _serverPeer = evPeer;
        }

        _connecting = false;
        IsConnected = true;
        _events.Enqueue(NetTransportEvent.Connected(ServerPeerId));
    }

    void HandleDisconnect(ENetPacketPeer? evPeer)
    {
        bool wasConnecting = _connecting;
        if (evPeer is not null && GodotObject.IsInstanceValid(evPeer))
            ENetTransportCodec.DrainQueuedPackets(evPeer);

        bool extraPeer = evPeer is not null && !ReferenceEquals(evPeer, _serverPeer);
        TearDownHost();
        if (extraPeer)
            ENetTransportCodec.DisposeObjectSafely(evPeer);

        string reason = wasConnecting ? "Connection failed or timed out" : "Disconnected from server";
        _events.Enqueue(NetTransportEvent.Disconnected(ServerPeerId, reason));
    }

    bool HandleReceive(ENetPacketPeer? evPeer, int channelIndex)
    {
        var peer = evPeer ?? _serverPeer;
        if (peer is null || !GodotObject.IsInstanceValid(peer))
            return true;

        NetChannel netChannel = ENetTransportCodec.DecodeChannel(channelIndex);
        while (peer.GetAvailablePacketCount() > 0)
        {
            byte[] packet = peer.GetPacket();
            if (peer.GetPacketError() != Error.Ok)
                continue;

            if (packet.Length > NetProtocol.MaxPacketBytes)
            {
                GD.PushWarning($"ENet client dropped oversized packet ({packet.Length} bytes) from server.");
                ENetTransportCodec.DrainQueuedPackets(peer);
                if (peer.IsActive())
                {
                    peer.PeerDisconnectNow(0);
                    if (_host is not null && GodotObject.IsInstanceValid(_host))
                        _host.Flush();
                }

                bool extraPeer = !ReferenceEquals(peer, _serverPeer);
                TearDownHost();
                if (extraPeer)
                    ENetTransportCodec.DisposeObjectSafely(peer);

                _events.Enqueue(NetTransportEvent.Disconnected(ServerPeerId, "Packet exceeded maximum size"));
                return false;
            }

            _events.Enqueue(NetTransportEvent.Data(ServerPeerId, netChannel, packet));
        }

        return true;
    }

    void TearDownHost()
    {
        IsConnected = false;
        _connecting = false;

        if (_host is { } host && GodotObject.IsInstanceValid(host))
        {
            host.Destroy();
            host.Dispose();
        }
        _host = null;

        ENetTransportCodec.DisposeObjectSafely(_serverPeer);
        _serverPeer = null;
    }
}
