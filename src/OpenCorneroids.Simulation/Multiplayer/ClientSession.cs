// Ours: client-side multiplayer session state machine hardened against malformed server packets (Godot-free).

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>Lifecycle state of a <see cref="ClientSession"/>.</summary>
public enum ClientSessionState : byte
{
    Disconnected = 0,
    Connecting = 1,
    Handshaking = 2,
    Connected = 3,
    Rejected = 4,
    Kicked = 5,
}

/// <summary>
/// Client-side multiplayer session state machine handling connection handshake, roster tracking,
/// chat send/receive, kick/reject handling, RTT pings, scoreboard snapshots, and M2 app-message dispatch.
/// </summary>
public sealed class ClientSession : IDisposable
{
    const int MaxChatHistory = 200;
    const int MaxDiagnosticEntries = 128;

    readonly record struct PendingPing(uint Sequence, long SentAtMs);

    readonly INetClientTransport _transport;
    readonly string _itemsetHash;
    readonly string _requestedName;
    readonly ushort _protocolVersion;
    readonly double _handshakeTimeoutSeconds;

    readonly Dictionary<int, PlayerInfo> _playersById = new();
    readonly List<ChatMessagePacket> _chatHistory = new();
    readonly List<string> _diagnostics = new();
    ScoreboardEntry[] _scoreboard = [];

    PendingPing? _pendingPing;
    uint _nextPingSequence = 1;
    double _connectStartedSeconds;
    bool _disposed;

    public ClientSession(
        INetClientTransport transport,
        string itemsetHash,
        string playerName = NetProtocol.DefaultPlayerName,
        ushort protocolVersion = NetProtocol.ProtocolVersion,
        double handshakeTimeoutSeconds = 10.0)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(itemsetHash);

        string trimmedHash = itemsetHash.Trim();
        if (trimmedHash.Length > NetProtocol.MaxItemsetHashLength)
            throw new ArgumentOutOfRangeException(nameof(itemsetHash), $"Itemset hash length cannot exceed {NetProtocol.MaxItemsetHashLength}.");

        _transport = transport;
        _itemsetHash = trimmedHash;
        _requestedName = NetSessionRules.SanitizePlayerName(playerName);
        _protocolVersion = protocolVersion;
        _handshakeTimeoutSeconds = Math.Max(0.0, handshakeTimeoutSeconds);
        AssignedName = _requestedName;
    }

    public ClientSessionState State { get; private set; } = ClientSessionState.Disconnected;

    public bool IsJoined => State == ClientSessionState.Connected;

    public int LocalPlayerId { get; private set; }

    public string AssignedName { get; private set; }

    public long ServerTick { get; private set; }

    public int PingMs { get; private set; }

    public double ElapsedSeconds { get; private set; }

    public RejectReason? LastRejectReason { get; private set; }

    public string? LastDisconnectReason { get; private set; }

    /// <summary>Current roster ordered deterministically by <see cref="PlayerInfo.PlayerId"/>.</summary>
    public IReadOnlyList<PlayerInfo> Players =>
        _playersById.Values.OrderBy(p => p.PlayerId).ToArray();

    /// <summary>Latest scoreboard received from the server (shown while Tab is held, as in the original).</summary>
    public IReadOnlyList<ScoreboardEntry> Scoreboard => _scoreboard;

    /// <summary>Bounded chat log received during this session.</summary>
    public IReadOnlyList<ChatMessagePacket> ChatHistory => _chatHistory;

    /// <summary>Bounded log of malformed-packet and protocol diagnostics.</summary>
    public IReadOnlyList<string> Diagnostics => _diagnostics;

    /// <summary>
    /// Extensible hook for world-sync/application messages received from the server:
    /// <c>(messageType, payloadMemory)</c>. Throwing <see cref="NetProtocolException"/> disconnects cleanly.
    /// </summary>
    public Action<MessageType, ReadOnlyMemory<byte>>? OnAppMessage { get; set; }

    public event Action<ServerWelcomeMessage>? Joined;
    public event Action<RejectReason, string>? Rejected;
    public event Action<string>? Kicked;
    public event Action<string>? Disconnected;
    public event Action<PlayerInfo>? PlayerJoined;
    public event Action<PlayerLeftMessage>? PlayerLeft;
    public event Action<ChatMessagePacket>? ChatReceived;
    public event Action<IReadOnlyList<ScoreboardEntry>>? ScoreboardUpdated;
    public event Action<string>? DiagnosticLogged;

    public void Connect(string host, int port = NetProtocol.DefaultPort)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Drain any stale events left over from a previously closed connection before reconnecting.
        while (_transport.TryDequeueEvent(out _)) { }

        LocalPlayerId = 0;
        AssignedName = _requestedName;
        ServerTick = 0;
        PingMs = 0;
        LastRejectReason = null;
        LastDisconnectReason = null;
        _pendingPing = null;
        _playersById.Clear();
        _scoreboard = [];
        _connectStartedSeconds = ElapsedSeconds;
        State = ClientSessionState.Connecting;

        _transport.Connect(host, port);
    }

    public void Disconnect(string reason = "Disconnected by client")
    {
        if (_disposed) return;

        string cleanReason = NetSessionRules.SanitizeReason(reason);
        if (cleanReason.Length == 0)
            cleanReason = "Disconnected";

        bool wasActive = State is ClientSessionState.Connecting or ClientSessionState.Handshaking or ClientSessionState.Connected;
        _transport.Disconnect(cleanReason);
        ResetConnectedData();

        if (wasActive)
        {
            State = ClientSessionState.Disconnected;
            LastDisconnectReason = cleanReason;
            Disconnected?.Invoke(cleanReason);
        }
    }

    /// <summary>
    /// Polls the underlying transport and processes queued events.
    /// Malformed or unexpected server packets never throw out of <see cref="Poll"/>:
    /// they record a diagnostic and cleanly close the session.
    /// </summary>
    public void Poll()
    {
        if (_disposed) return;

        _transport.Poll();

        while (_transport.TryDequeueEvent(out var ev))
        {
            try
            {
                if (!HandleTransportEvent(ev))
                    break;
            }
            catch (NetProtocolException ex)
            {
                RecordDiagnostic($"Dropped connection due to malformed server packet: {ex.Message}");
                _transport.Disconnect("Malformed packet");
                while (_transport.TryDequeueEvent(out _)) { }
                ResetConnectedData();
                State = ClientSessionState.Disconnected;
                LastDisconnectReason = "Malformed packet from server";
                Disconnected?.Invoke(LastDisconnectReason);
                break;
            }
        }
    }

    /// <summary>Advances deterministic client simulation time by <paramref name="dtSeconds"/> and checks handshake timeout.</summary>
    public void Tick(double dtSeconds)
    {
        if (_disposed) return;
        if (!double.IsFinite(dtSeconds) || dtSeconds < 0.0) return;

        ElapsedSeconds += dtSeconds;

        if (_handshakeTimeoutSeconds > 0.0 &&
            State is ClientSessionState.Connecting or ClientSessionState.Handshaking &&
            ElapsedSeconds - _connectStartedSeconds >= _handshakeTimeoutSeconds)
        {
            const string reason = "Handshake timed out";
            RecordDiagnostic(reason);
            _transport.Disconnect(reason);
            ResetConnectedData();
            State = ClientSessionState.Disconnected;
            LastDisconnectReason = reason;
            Disconnected?.Invoke(reason);
        }
    }

    /// <summary>Sanitizes, length-caps, and sends a chat message to the server when joined.</summary>
    public bool SendChat(string text)
    {
        if (_disposed || State != ClientSessionState.Connected)
            return false;

        string clean = NetSessionRules.SanitizeChatText(text);
        if (clean.Length == 0)
            return false;

        byte[] packet = new ChatMessagePacket(LocalPlayerId, AssignedName, clean, IsSystem: false).Encode();
        _transport.Send(packet, NetChannel.Reliable);
        return true;
    }

    /// <summary>Sends a client-initiated RTT ping to the server.</summary>
    public bool SendPing()
    {
        if (_disposed || State != ClientSessionState.Connected)
            return false;

        uint seq = _nextPingSequence++;
        if (_nextPingSequence == 0) _nextPingSequence = 1;
        long nowMs = CurrentTimeMs();
        _pendingPing = new PendingPing(seq, nowMs);

        byte[] packet = new PingMessage(seq, nowMs).Encode();
        _transport.Send(packet, NetChannel.Unreliable);
        return true;
    }

    /// <summary>Encodes and sends an application/world-sync message to the server once joined.</summary>
    public bool SendAppMessage(
        MessageType type,
        Action<NetBinaryWriter>? writePayload = null,
        NetChannel channel = NetChannel.Reliable)
    {
        if (_disposed || State != ClientSessionState.Connected)
            return false;

        byte[] packet = NetProtocol.EncodePacket(type, writePayload);
        _transport.Send(packet, channel);
        return true;
    }

    /// <summary>Sends a pre-encoded packet to the server once joined.</summary>
    public bool SendRawPacket(ReadOnlySpan<byte> packet, NetChannel channel = NetChannel.Reliable)
    {
        if (_disposed || State != ClientSessionState.Connected)
            return false;

        _transport.Send(packet, channel);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Disconnect("Client disposed");
        _disposed = true;
    }

    bool HandleTransportEvent(NetTransportEvent ev)
    {
        switch (ev.Kind)
        {
            case NetEventKind.Connected:
                if (State != ClientSessionState.Connecting)
                    return true;
                State = ClientSessionState.Handshaking;
                byte[] hello = new ClientHelloMessage(_protocolVersion, _itemsetHash, _requestedName).Encode();
                _transport.Send(hello, NetChannel.Reliable);
                return true;

            case NetEventKind.Disconnected:
                ResetConnectedData();
                if (State is ClientSessionState.Rejected or ClientSessionState.Kicked)
                    return true;

                string reason = NetSessionRules.SanitizeReason(ev.Reason);
                if (reason.Length == 0) reason = "Disconnected";
                State = ClientSessionState.Disconnected;
                LastDisconnectReason = reason;
                Disconnected?.Invoke(reason);
                return true;

            case NetEventKind.Data:
                return HandleDataEvent(ev);

            default:
                throw new NetProtocolException($"Unknown transport event kind {(byte)ev.Kind}.");
        }
    }

    bool HandleDataEvent(NetTransportEvent ev)
    {
        if (State is ClientSessionState.Disconnected or ClientSessionState.Rejected or ClientSessionState.Kicked)
            return true;

        if (ev.Payload is null || ev.Payload.Length == 0)
            throw new NetProtocolException("Received empty packet from server.");

        MessageType type = NetProtocol.DecodeHeader(ev.Payload.AsMemory(), out ReadOnlyMemory<byte> payload);

        if (State != ClientSessionState.Connected)
            return HandlePreJoinMessage(type, payload);

        return HandleConnectedMessage(type, payload, ev.Channel);
    }

    bool HandlePreJoinMessage(MessageType type, ReadOnlyMemory<byte> payload)
    {
        switch (type)
        {
            case MessageType.ServerWelcome:
            {
                if (State != ClientSessionState.Handshaking)
                    throw new NetProtocolException("Received ServerWelcome outside Handshaking state.");

                var welcome = ServerWelcomeMessage.Read(new NetBinaryReader(payload));
                LocalPlayerId = welcome.AssignedPlayerId;
                AssignedName = welcome.AssignedName;
                ServerTick = welcome.ServerTick;

                _playersById.Clear();
                for (int i = 0; i < welcome.ExistingPlayers.Count; i++)
                {
                    var p = welcome.ExistingPlayers[i];
                    _playersById[p.PlayerId] = p;
                }
                _playersById[LocalPlayerId] = new PlayerInfo(LocalPlayerId, AssignedName);

                State = ClientSessionState.Connected;
                Joined?.Invoke(welcome);
                return true;
            }

            case MessageType.ServerReject:
            {
                var reject = ServerRejectMessage.Read(new NetBinaryReader(payload));
                LastRejectReason = reject.Reason;
                LastDisconnectReason = reject.Detail;
                State = ClientSessionState.Rejected;
                ResetConnectedData();
                _transport.Disconnect(reject.Detail);
                Rejected?.Invoke(reject.Reason, reject.Detail);
                return true;
            }

            case MessageType.KickNotice:
            {
                var notice = KickNoticeMessage.Read(new NetBinaryReader(payload));
                LastDisconnectReason = notice.Reason;
                State = ClientSessionState.Kicked;
                ResetConnectedData();
                _transport.Disconnect(notice.Reason);
                Kicked?.Invoke(notice.Reason);
                return true;
            }

            default:
                throw new NetProtocolException($"Received {type} before handshake completed.");
        }
    }

    bool HandleConnectedMessage(MessageType type, ReadOnlyMemory<byte> payload, NetChannel channel)
    {
        switch (type)
        {
            case MessageType.ClientHello:
            case MessageType.ServerWelcome:
                throw new NetProtocolException($"Unexpected {type} after handshake already completed.");

            case MessageType.ServerReject:
            {
                var reject = ServerRejectMessage.Read(new NetBinaryReader(payload));
                LastRejectReason = reject.Reason;
                LastDisconnectReason = reject.Detail;
                State = ClientSessionState.Rejected;
                ResetConnectedData();
                _transport.Disconnect(reject.Detail);
                Rejected?.Invoke(reject.Reason, reject.Detail);
                return true;
            }

            case MessageType.KickNotice:
            {
                var notice = KickNoticeMessage.Read(new NetBinaryReader(payload));
                LastDisconnectReason = notice.Reason;
                State = ClientSessionState.Kicked;
                ResetConnectedData();
                _transport.Disconnect(notice.Reason);
                Kicked?.Invoke(notice.Reason);
                return true;
            }

            case MessageType.PlayerJoined:
            {
                var msg = PlayerJoinedMessage.Read(new NetBinaryReader(payload));
                var info = new PlayerInfo(msg.PlayerId, msg.Name);
                _playersById[msg.PlayerId] = info;
                PlayerJoined?.Invoke(info);
                return true;
            }

            case MessageType.PlayerLeft:
            {
                var msg = PlayerLeftMessage.Read(new NetBinaryReader(payload));
                _playersById.Remove(msg.PlayerId);
                if (_scoreboard.Length > 0)
                    _scoreboard = _scoreboard.Where(e => e.PlayerId != msg.PlayerId).ToArray();
                PlayerLeft?.Invoke(msg);
                return true;
            }

            case MessageType.ChatMessage:
            {
                var msg = ChatMessagePacket.Read(new NetBinaryReader(payload));
                if (_chatHistory.Count >= MaxChatHistory)
                    _chatHistory.RemoveAt(0);
                _chatHistory.Add(msg);
                ChatReceived?.Invoke(msg);
                return true;
            }

            case MessageType.Ping:
            {
                var ping = PingMessage.Read(new NetBinaryReader(payload));
                byte[] pong = new PongMessage(ping.Sequence, ping.TimestampMs).Encode();
                _transport.Send(pong, channel);
                return true;
            }

            case MessageType.Pong:
            {
                var pong = PongMessage.Read(new NetBinaryReader(payload));
                if (_pendingPing is { } pending &&
                    pending.Sequence == pong.Sequence &&
                    pending.SentAtMs == pong.EchoedTimestampMs)
                {
                    _pendingPing = null;
                    long rtt = Math.Clamp(CurrentTimeMs() - pending.SentAtMs, 0L, 60_000L);
                    PingMs = (int)rtt;
                }
                return true;
            }

            case MessageType.ScoreboardSync:
            {
                var board = ScoreboardSyncMessage.Read(new NetBinaryReader(payload));
                _scoreboard = board.Entries.ToArray();
                ScoreboardUpdated?.Invoke(_scoreboard);
                return true;
            }

            default:
                OnAppMessage?.Invoke(type, payload);
                return true;
        }
    }

    void ResetConnectedData()
    {
        LocalPlayerId = 0;
        _pendingPing = null;
        _playersById.Clear();
        _scoreboard = [];
    }

    long CurrentTimeMs() => (long)Math.Round(ElapsedSeconds * 1000.0);

    void RecordDiagnostic(string message)
    {
        if (_diagnostics.Count >= MaxDiagnosticEntries)
            _diagnostics.RemoveAt(0);
        _diagnostics.Add(message);
        DiagnosticLogged?.Invoke(message);
    }
}
