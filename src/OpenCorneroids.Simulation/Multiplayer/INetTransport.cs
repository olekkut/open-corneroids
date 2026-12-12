// Ours: Godot-free transport abstractions so in-memory tests and ENet adapters share one session stack.

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>Kind of event produced by a multiplayer transport.</summary>
public enum NetEventKind : byte
{
    Connected = 0,
    Disconnected = 1,
    Data = 2,
}

/// <summary>Single transport event dequeued by <see cref="ServerSession"/> or <see cref="ClientSession"/>.</summary>
public readonly record struct NetTransportEvent(
    NetEventKind Kind,
    int PeerId,
    NetChannel Channel,
    byte[]? Payload,
    string? Reason)
{
    public static NetTransportEvent Connected(int peerId) =>
        new(NetEventKind.Connected, peerId, NetChannel.Reliable, null, null);

    public static NetTransportEvent Disconnected(int peerId, string? reason = null) =>
        new(NetEventKind.Disconnected, peerId, NetChannel.Reliable, null, reason);

    public static NetTransportEvent Data(int peerId, NetChannel channel, byte[] payload) =>
        new(NetEventKind.Data, peerId, channel, payload, null);
}

/// <summary>
/// Server-side packet transport abstraction (implemented by <see cref="InMemoryServerTransport"/> for unit tests
/// and by ENet in the Godot layer).
/// </summary>
public interface INetServerTransport : IDisposable
{
    /// <summary>True while the server socket/endpoint is accepting connections.</summary>
    bool IsListening { get; }

    /// <summary>Bound UDP/logical port, or 0 when not listening.</summary>
    int Port { get; }

    /// <summary>Starts listening on <paramref name="port"/> with capacity for up to <paramref name="maxPeers"/> peers.</summary>
    void Start(int port, int maxPeers);

    /// <summary>Stops listening and disconnects all active peers.</summary>
    void Stop();

    /// <summary>Optional transport service hook invoked at the start of <see cref="ServerSession.Poll"/>.</summary>
    void Poll() { }

    /// <summary>Dequeues the next transport event if one is ready.</summary>
    bool TryDequeueEvent(out NetTransportEvent ev);

    /// <summary>Sends a framed packet to <paramref name="peerId"/> on <paramref name="channel"/>.</summary>
    void Send(int peerId, ReadOnlySpan<byte> data, NetChannel channel);

    /// <summary>Disconnects <paramref name="peerId"/> after flushing prior reliable packets where supported.</summary>
    void DisconnectPeer(int peerId, string reason);
}

/// <summary>
/// Client-side packet transport abstraction (implemented by <see cref="InMemoryClientTransport"/> for unit tests
/// and by ENet in the Godot layer).
/// </summary>
public interface INetClientTransport : IDisposable
{
    /// <summary>True while the underlying transport peer is connected to the server.</summary>
    bool IsConnected { get; }

    /// <summary>Initiates a connection to <paramref name="host"/> on <paramref name="port"/>.</summary>
    void Connect(string host, int port);

    /// <summary>Disconnects from the server with an optional human-readable reason.</summary>
    void Disconnect(string reason);

    /// <summary>Optional transport service hook invoked at the start of <see cref="ClientSession.Poll"/>.</summary>
    void Poll() { }

    /// <summary>Dequeues the next transport event if one is ready.</summary>
    bool TryDequeueEvent(out NetTransportEvent ev);

    /// <summary>Sends a framed packet to the server on <paramref name="channel"/>.</summary>
    void Send(ReadOnlySpan<byte> data, NetChannel channel);
}
