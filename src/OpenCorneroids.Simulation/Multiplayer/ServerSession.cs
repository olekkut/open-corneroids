// Ours: server-authoritative multiplayer session state machine hardened against malformed peer traffic (Godot-free).
// Multiplayer is server-authoritative, as in the original: the server validates handshakes, owns player identity,
// relays chat, tracks scoreboard stats, and isolates malformed traffic per peer.

using System.Globalization;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>Authoritative session record for one authenticated player connected to <see cref="ServerSession"/>.</summary>
public sealed class ServerPlayer
{
    internal ServerPlayer(int peerId, int playerId, string name, double joinedAtSeconds)
    {
        PeerId = peerId;
        PlayerId = playerId;
        Name = name;
        JoinedAtSeconds = joinedAtSeconds;
    }

    public int PeerId { get; }

    public int PlayerId { get; }

    public string Name { get; }

    public int PingMs { get; internal set; }

    public int BlocksPlaced { get; set; }

    public int Deaths { get; set; }

    public double JoinedAtSeconds { get; }

    public PlayerInfo ToPlayerInfo() => new(PlayerId, Name);

    public ScoreboardEntry ToScoreboardEntry() => new(PlayerId, Name, PingMs, BlocksPlaced, Deaths);
}

/// <summary>
/// Server-side multiplayer session state machine managing transport events, handshake validation,
/// player roster/name deduplication, chat relay, kicks, RTT measurement, scoreboard sync, and M2 app-message dispatch.
/// </summary>
public sealed class ServerSession : IDisposable
{
    const int MaxDiagnosticEntries = 128;
    const int ExtraTransportPeers = 8;

    readonly record struct PendingPing(uint Sequence, long SentAtMs);

    readonly INetServerTransport _transport;
    readonly Dictionary<int, double> _pendingPeers = new();
    readonly Dictionary<int, ServerPlayer> _playersByPeer = new();
    readonly Dictionary<int, ServerPlayer> _playersById = new();
    readonly Dictionary<int, PendingPing> _pendingPingsByPeer = new();
    readonly List<string> _diagnostics = new();

    readonly double _handshakeTimeoutSeconds;
    readonly double _pingIntervalSeconds;
    readonly double _scoreboardIntervalSeconds;

    int _maxPlayers;
    int _nextPlayerId = 1;
    uint _nextPingSequence = 1;
    double _nextPingAtSeconds;
    double _nextScoreboardAtSeconds;
    bool _disposed;

    public ServerSession(
        INetServerTransport transport,
        string expectedItemsetHash,
        int maxPlayers = NetProtocol.DefaultMaxPlayers,
        double handshakeTimeoutSeconds = 10.0,
        double pingIntervalSeconds = 2.0,
        double scoreboardIntervalSeconds = 1.0)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(expectedItemsetHash);

        string hash = expectedItemsetHash.Trim();
        if (hash.Length > NetProtocol.MaxItemsetHashLength)
            throw new ArgumentOutOfRangeException(nameof(expectedItemsetHash), $"Itemset hash length cannot exceed {NetProtocol.MaxItemsetHashLength}.");

        _transport = transport;
        ExpectedItemsetHash = hash;
        _maxPlayers = ClampMaxPlayers(maxPlayers);
        _handshakeTimeoutSeconds = Math.Max(0.0, handshakeTimeoutSeconds);
        _pingIntervalSeconds = Math.Max(0.0, pingIntervalSeconds);
        _scoreboardIntervalSeconds = Math.Max(0.0, scoreboardIntervalSeconds);
        _nextPingAtSeconds = _pingIntervalSeconds;
        _nextScoreboardAtSeconds = _scoreboardIntervalSeconds;
    }

    public bool IsRunning => !_disposed && _transport.IsListening;

    public int Port => _transport.Port;

    public string ExpectedItemsetHash { get; }

    public int MaxPlayers
    {
        get => _maxPlayers;
        set => _maxPlayers = ClampMaxPlayers(value);
    }

    public long ServerTick { get; private set; }

    public double ElapsedSeconds { get; private set; }

    public int PlayerCount => _playersById.Count;

    public int PendingPeerCount => _pendingPeers.Count;

    /// <summary>Snapshot of currently authenticated players ordered deterministically by <see cref="ServerPlayer.PlayerId"/>.</summary>
    public IReadOnlyList<ServerPlayer> Players =>
        _playersById.Values.OrderBy(p => p.PlayerId).ToArray();

    /// <summary>Bounded log of recent malformed-packet and protocol diagnostics.</summary>
    public IReadOnlyList<string> Diagnostics => _diagnostics;

    /// <summary>
    /// Extensible hook for world-sync/application messages received from authenticated players:
    /// <c>(playerId, messageType, payloadMemory)</c>. Throwing <see cref="NetProtocolException"/> drops only the offending peer.
    /// </summary>
    public Action<int, MessageType, ReadOnlyMemory<byte>>? OnAppMessage { get; set; }

    public event Action<ServerPlayer>? PlayerJoined;
    public event Action<ServerPlayer, string>? PlayerLeft;
    public event Action<ChatMessagePacket>? ChatReceived;
    public event Action<string>? DiagnosticLogged;

    public void Start(int port = NetProtocol.DefaultPort)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (port is < 1 or > NetProtocol.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port), port, $"Port must be between 1 and {NetProtocol.MaxPort}.");

        int transportMaxPeers = Math.Max(_maxPlayers + ExtraTransportPeers, NetProtocol.MaxSupportedPlayers + ExtraTransportPeers);
        _transport.Start(port, transportMaxPeers);
    }

    public void Stop(string reason = "Server shutting down")
    {
        if (!IsRunning) return;

        string cleanReason = NetSessionRules.SanitizeReason(reason);
        if (cleanReason.Length == 0)
            cleanReason = "Server shutting down";

        byte[] kickPacket = new KickNoticeMessage(cleanReason).Encode();
        foreach (var player in _playersById.Values.OrderBy(p => p.PlayerId))
            _transport.Send(player.PeerId, kickPacket, NetChannel.Reliable);

        _transport.Stop();
        _pendingPeers.Clear();
        _playersByPeer.Clear();
        _playersById.Clear();
        _pendingPingsByPeer.Clear();
    }

    /// <summary>
    /// Polls the underlying transport and processes all queued events.
    /// Malformed, truncated, oversized, or protocol-violating packets never throw out of <see cref="Poll"/>:
    /// they record a diagnostic and drop only the offending peer.
    /// </summary>
    public void Poll()
    {
        if (_disposed || !_transport.IsListening) return;

        _transport.Poll();

        while (_transport.TryDequeueEvent(out var ev))
        {
            try
            {
                HandleTransportEvent(ev);
            }
            catch (NetProtocolException ex)
            {
                HandlePeerProtocolViolation(ev.PeerId, ex.Message);
            }
        }
    }

    /// <summary>
    /// Advances deterministic server simulation time by <paramref name="dtSeconds"/>, expires timed-out handshakes,
    /// and drives periodic RTT pings and scoreboard broadcasts.
    /// </summary>
    public void Tick(double dtSeconds)
    {
        if (_disposed || !_transport.IsListening) return;
        if (!double.IsFinite(dtSeconds) || dtSeconds < 0.0) return;

        ElapsedSeconds += dtSeconds;
        ServerTick++;

        ExpirePendingHandshakes();

        if (_pingIntervalSeconds > 0.0 && ElapsedSeconds >= _nextPingAtSeconds)
        {
            SendPingAll();
            while (_nextPingAtSeconds <= ElapsedSeconds)
                _nextPingAtSeconds += _pingIntervalSeconds;
        }

        if (_scoreboardIntervalSeconds > 0.0 && ElapsedSeconds >= _nextScoreboardAtSeconds)
        {
            if (_playersById.Count > 0)
                BroadcastScoreboard();
            while (_nextScoreboardAtSeconds <= ElapsedSeconds)
                _nextScoreboardAtSeconds += _scoreboardIntervalSeconds;
        }
    }

    public bool TryGetPlayer(int playerId, out ServerPlayer? player) =>
        _playersById.TryGetValue(playerId, out player);

    public bool TryGetPlayerByPeer(int peerId, out ServerPlayer? player) =>
        _playersByPeer.TryGetValue(peerId, out player);

    /// <summary>Finds a connected player by numeric player ID or case-insensitive display name.</summary>
    public bool TryFindPlayer(string nameOrId, out ServerPlayer? player)
    {
        player = null;
        if (string.IsNullOrWhiteSpace(nameOrId)) return false;

        string needle = nameOrId.Trim();
        if (int.TryParse(needle, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) &&
            _playersById.TryGetValue(id, out player))
        {
            return true;
        }

        foreach (var candidate in _playersById.Values)
        {
            if (string.Equals(candidate.Name, needle, StringComparison.OrdinalIgnoreCase))
            {
                player = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>Kicks a player by ID or name, delivering <see cref="KickNoticeMessage"/> before disconnecting them.</summary>
    public bool KickPlayer(string nameOrId, string reason = "Kicked by server")
    {
        if (!TryFindPlayer(nameOrId, out var player) || player is null)
            return false;

        return KickPlayerById(player.PlayerId, reason);
    }

    /// <summary>Kicks a player by <paramref name="playerId"/>, delivering <see cref="KickNoticeMessage"/> before disconnecting.</summary>
    public bool KickPlayerById(int playerId, string reason = "Kicked by server")
    {
        if (!IsRunning || !_playersById.TryGetValue(playerId, out var player))
            return false;

        string cleanReason = NetSessionRules.SanitizeReason(reason);
        if (cleanReason.Length == 0)
            cleanReason = "Kicked by server";

        byte[] kickPacket = new KickNoticeMessage(cleanReason).Encode();
        _transport.Send(player.PeerId, kickPacket, NetChannel.Reliable);

        RemoveAuthenticatedPlayer(player, $"Kicked: {cleanReason}", disconnectTransport: true, transportReason: cleanReason);
        return true;
    }

    /// <summary>Broadcasts an authoritative system chat message (<c>SenderPlayerId = 0, IsSystem = true</c>).</summary>
    public ChatMessagePacket? SendSystemMessage(string text)
    {
        if (!IsRunning) return null;

        string clean = NetSessionRules.SanitizeChatText(text);
        if (clean.Length == 0) return null;

        var msg = new ChatMessagePacket(0, "Server", clean, IsSystem: true);
        BroadcastRaw(msg.Encode(), NetChannel.Reliable);
        ChatReceived?.Invoke(msg);
        return msg;
    }

    /// <summary>Broadcasts a server-originated named chat message (for example from a console <c>say</c> command).</summary>
    public ChatMessagePacket? SendServerChat(string senderName, string text)
    {
        if (!IsRunning) return null;

        string cleanText = NetSessionRules.SanitizeChatText(text);
        if (cleanText.Length == 0) return null;

        string cleanSender = NetSessionRules.SanitizePlayerName(senderName);
        var msg = new ChatMessagePacket(0, cleanSender, cleanText, IsSystem: false);
        BroadcastRaw(msg.Encode(), NetChannel.Reliable);
        ChatReceived?.Invoke(msg);
        return msg;
    }

    /// <summary>Sends a server-initiated RTT ping to a specific player.</summary>
    public bool SendPing(int playerId)
    {
        if (!IsRunning || !_playersById.TryGetValue(playerId, out var player))
            return false;

        SendPingToPlayer(player);
        return true;
    }

    /// <summary>Sends a server-initiated RTT ping to every authenticated player.</summary>
    public void SendPingAll()
    {
        if (!IsRunning || _playersById.Count == 0) return;

        foreach (var player in _playersById.Values.OrderBy(p => p.PlayerId))
            SendPingToPlayer(player);
    }

    public ScoreboardSyncMessage BuildScoreboard()
    {
        var entries = _playersById.Values
            .OrderBy(p => p.PlayerId)
            .Select(p => p.ToScoreboardEntry())
            .ToArray();
        return new ScoreboardSyncMessage(entries);
    }

    public void BroadcastScoreboard()
    {
        if (!IsRunning || _playersById.Count == 0) return;
        BroadcastRaw(BuildScoreboard().Encode(), NetChannel.Reliable);
    }

    public void RecordBlockPlaced(int playerId, int delta = 1)
    {
        if (delta > 0 && _playersById.TryGetValue(playerId, out var player))
            player.BlocksPlaced = checked(player.BlocksPlaced + delta);
    }

    public void RecordPlayerDeath(int playerId, int delta = 1)
    {
        if (delta > 0 && _playersById.TryGetValue(playerId, out var player))
            player.Deaths = checked(player.Deaths + delta);
    }

    /// <summary>Encodes and sends an application/world-sync packet to a single authenticated player.</summary>
    public bool SendToPlayer(
        int playerId,
        MessageType type,
        Action<NetBinaryWriter>? writePayload = null,
        NetChannel channel = NetChannel.Reliable)
    {
        if (!IsRunning || !_playersById.TryGetValue(playerId, out var player))
            return false;

        byte[] packet = NetProtocol.EncodePacket(type, writePayload);
        _transport.Send(player.PeerId, packet, channel);
        return true;
    }

    /// <summary>Sends a pre-encoded packet to a single authenticated player.</summary>
    public bool SendRawToPlayer(int playerId, ReadOnlySpan<byte> packet, NetChannel channel = NetChannel.Reliable)
    {
        if (!IsRunning || !_playersById.TryGetValue(playerId, out var player))
            return false;

        _transport.Send(player.PeerId, packet, channel);
        return true;
    }

    /// <summary>Encodes once and broadcasts a packet to all authenticated players (optionally excluding one).</summary>
    public void Broadcast(
        MessageType type,
        Action<NetBinaryWriter>? writePayload = null,
        NetChannel channel = NetChannel.Reliable,
        int? excludePlayerId = null)
    {
        if (!IsRunning || _playersById.Count == 0) return;
        byte[] packet = NetProtocol.EncodePacket(type, writePayload);
        BroadcastRaw(packet, channel, excludePlayerId);
    }

    /// <summary>Broadcasts a pre-encoded packet to all authenticated players (optionally excluding one).</summary>
    public void BroadcastRaw(ReadOnlySpan<byte> packet, NetChannel channel = NetChannel.Reliable, int? excludePlayerId = null)
    {
        if (!IsRunning || _playersById.Count == 0) return;

        foreach (var player in _playersById.Values.OrderBy(p => p.PlayerId))
        {
            if (excludePlayerId.HasValue && player.PlayerId == excludePlayerId.Value)
                continue;
            _transport.Send(player.PeerId, packet, channel);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }

    void HandleTransportEvent(NetTransportEvent ev)
    {
        switch (ev.Kind)
        {
            case NetEventKind.Connected:
                if (!_playersByPeer.ContainsKey(ev.PeerId) && !_pendingPeers.ContainsKey(ev.PeerId))
                    _pendingPeers[ev.PeerId] = ElapsedSeconds;
                break;

            case NetEventKind.Disconnected:
                _pendingPeers.Remove(ev.PeerId);
                _pendingPingsByPeer.Remove(ev.PeerId);
                if (_playersByPeer.TryGetValue(ev.PeerId, out var leaving))
                {
                    string reason = NetSessionRules.SanitizeReason(ev.Reason);
                    if (reason.Length == 0) reason = "Disconnected";
                    RemoveAuthenticatedPlayer(leaving, reason, disconnectTransport: false, transportReason: null);
                }
                break;

            case NetEventKind.Data:
                HandleDataEvent(ev);
                break;

            default:
                throw new NetProtocolException($"Unknown transport event kind {(byte)ev.Kind}.");
        }
    }

    void HandleDataEvent(NetTransportEvent ev)
    {
        bool isAuthenticated = _playersByPeer.TryGetValue(ev.PeerId, out var player);
        bool isPending = !isAuthenticated && _pendingPeers.ContainsKey(ev.PeerId);

        if (!isAuthenticated && !isPending)
        {
            RecordDiagnostic($"Ignored packet from unknown or already-dropped peer {ev.PeerId}.");
            return;
        }

        if (ev.Payload is null || ev.Payload.Length == 0)
            throw new NetProtocolException("Received empty packet.");

        MessageType type = NetProtocol.DecodeHeader(ev.Payload.AsMemory(), out ReadOnlyMemory<byte> payload);

        if (isPending)
        {
            if (type != MessageType.ClientHello)
                throw new NetProtocolException($"Received {type} before completing handshake.");

            HandleClientHello(ev.PeerId, new NetBinaryReader(payload));
            return;
        }

        HandleAuthenticatedMessage(player!, type, payload, ev.Channel);
    }

    void HandleClientHello(int peerId, NetBinaryReader reader)
    {
        ClientHelloMessage hello = ClientHelloMessage.Read(reader);

        if (hello.ProtocolVersion != NetProtocol.ProtocolVersion)
        {
            RejectPendingPeer(
                peerId,
                RejectReason.ProtocolMismatch,
                $"Protocol version mismatch: server uses v{NetProtocol.ProtocolVersion}, client sent v{hello.ProtocolVersion}.");
            return;
        }

        if (!string.Equals(hello.ItemsetHash, ExpectedItemsetHash, StringComparison.Ordinal))
        {
            RejectPendingPeer(
                peerId,
                RejectReason.ItemsetMismatch,
                "Itemset mismatch: client itemset does not match the server's itemset.");
            return;
        }

        if (_playersById.Count >= _maxPlayers)
        {
            RejectPendingPeer(
                peerId,
                RejectReason.ServerFull,
                $"Server is full ({_playersById.Count}/{_maxPlayers}).");
            return;
        }

        string assignedName = NetSessionRules.DeduplicatePlayerName(
            hello.PlayerName,
            _playersById.Values.Select(p => p.Name));

        PlayerInfo[] existingPlayers = _playersById.Values
            .OrderBy(p => p.PlayerId)
            .Select(p => p.ToPlayerInfo())
            .ToArray();

        int playerId = _nextPlayerId++;
        var player = new ServerPlayer(peerId, playerId, assignedName, ElapsedSeconds);

        _pendingPeers.Remove(peerId);
        _playersByPeer[peerId] = player;
        _playersById[playerId] = player;

        byte[] welcome = new ServerWelcomeMessage(playerId, assignedName, ServerTick, existingPlayers).Encode();
        _transport.Send(peerId, welcome, NetChannel.Reliable);

        byte[] joined = new PlayerJoinedMessage(playerId, assignedName).Encode();
        BroadcastRaw(joined, NetChannel.Reliable, excludePlayerId: playerId);

        BroadcastScoreboard();
        PlayerJoined?.Invoke(player);
    }

    void HandleAuthenticatedMessage(ServerPlayer player, MessageType type, ReadOnlyMemory<byte> payload, NetChannel channel)
    {
        switch (type)
        {
            case MessageType.ClientHello:
                throw new NetProtocolException("Duplicate ClientHello received after handshake.");

            case MessageType.ServerWelcome:
            case MessageType.ServerReject:
            case MessageType.PlayerJoined:
            case MessageType.PlayerLeft:
            case MessageType.KickNotice:
            case MessageType.ScoreboardSync:
                throw new NetProtocolException($"Client sent server-only message {type}.");

            case MessageType.ChatMessage:
            {
                var incoming = ChatMessagePacket.Read(new NetBinaryReader(payload));
                string sanitized = NetSessionRules.SanitizeChatText(incoming.Text);
                if (sanitized.Length == 0)
                    return;

                // Server-authoritative identity: never trust client-supplied sender ID, name, or system flag.
                var relay = new ChatMessagePacket(player.PlayerId, player.Name, sanitized, IsSystem: false);
                BroadcastRaw(relay.Encode(), NetChannel.Reliable);
                ChatReceived?.Invoke(relay);
                return;
            }

            case MessageType.Ping:
            {
                var ping = PingMessage.Read(new NetBinaryReader(payload));
                byte[] pong = new PongMessage(ping.Sequence, ping.TimestampMs).Encode();
                _transport.Send(player.PeerId, pong, channel);
                return;
            }

            case MessageType.Pong:
            {
                var pong = PongMessage.Read(new NetBinaryReader(payload));
                if (_pendingPingsByPeer.TryGetValue(player.PeerId, out var pending) &&
                    pending.Sequence == pong.Sequence &&
                    pending.SentAtMs == pong.EchoedTimestampMs)
                {
                    _pendingPingsByPeer.Remove(player.PeerId);
                    long nowMs = CurrentTimeMs();
                    long rtt = Math.Clamp(nowMs - pending.SentAtMs, 0L, 60_000L);
                    player.PingMs = (int)rtt;
                }
                return;
            }

            default:
                OnAppMessage?.Invoke(player.PlayerId, type, payload);
                return;
        }
    }

    void RejectPendingPeer(int peerId, RejectReason reason, string detail)
    {
        string cleanDetail = NetSessionRules.SanitizeReason(detail);
        _pendingPeers.Remove(peerId);
        byte[] reject = new ServerRejectMessage(reason, cleanDetail).Encode();
        _transport.Send(peerId, reject, NetChannel.Reliable);
        _transport.DisconnectPeer(peerId, cleanDetail);
    }

    void HandlePeerProtocolViolation(int peerId, string errorMessage)
    {
        RecordDiagnostic($"Dropped peer {peerId}: {errorMessage}");

        if (_pendingPeers.ContainsKey(peerId))
        {
            RejectPendingPeer(peerId, RejectReason.MalformedPacket, "Malformed packet.");
            return;
        }

        if (_playersByPeer.TryGetValue(peerId, out var player))
        {
            RemoveAuthenticatedPlayer(player, "Malformed packet", disconnectTransport: true, transportReason: "Malformed packet");
            return;
        }

        _transport.DisconnectPeer(peerId, "Malformed packet");
    }

    void RemoveAuthenticatedPlayer(ServerPlayer player, string broadcastReason, bool disconnectTransport, string? transportReason)
    {
        _playersByPeer.Remove(player.PeerId);
        _playersById.Remove(player.PlayerId);
        _pendingPingsByPeer.Remove(player.PeerId);

        if (disconnectTransport)
            _transport.DisconnectPeer(player.PeerId, transportReason ?? broadcastReason);

        string safeReason = NetSessionRules.SanitizeReason(broadcastReason);
        byte[] leftPacket = new PlayerLeftMessage(player.PlayerId, player.Name, safeReason).Encode();
        BroadcastRaw(leftPacket, NetChannel.Reliable);

        if (_playersById.Count > 0)
            BroadcastScoreboard();

        PlayerLeft?.Invoke(player, safeReason);
    }

    void ExpirePendingHandshakes()
    {
        if (_handshakeTimeoutSeconds <= 0.0 || _pendingPeers.Count == 0)
            return;

        List<int>? expired = null;
        foreach (var (peerId, connectedAt) in _pendingPeers)
        {
            if (ElapsedSeconds - connectedAt >= _handshakeTimeoutSeconds)
            {
                expired ??= new List<int>();
                expired.Add(peerId);
            }
        }

        if (expired is null) return;

        foreach (int peerId in expired)
        {
            RecordDiagnostic($"Dropped peer {peerId}: Handshake timed out.");
            RejectPendingPeer(peerId, RejectReason.Other, "Handshake timed out.");
        }
    }

    void SendPingToPlayer(ServerPlayer player)
    {
        uint seq = _nextPingSequence++;
        if (_nextPingSequence == 0) _nextPingSequence = 1;
        long nowMs = CurrentTimeMs();
        _pendingPingsByPeer[player.PeerId] = new PendingPing(seq, nowMs);
        byte[] ping = new PingMessage(seq, nowMs).Encode();
        _transport.Send(player.PeerId, ping, NetChannel.Unreliable);
    }

    long CurrentTimeMs() => (long)Math.Round(ElapsedSeconds * 1000.0);

    void RecordDiagnostic(string message)
    {
        if (_diagnostics.Count >= MaxDiagnosticEntries)
            _diagnostics.RemoveAt(0);
        _diagnostics.Add(message);
        DiagnosticLogged?.Invoke(message);
    }

    static int ClampMaxPlayers(int value) =>
        Math.Clamp(value, NetProtocol.MinMaxPlayers, NetProtocol.MaxSupportedPlayers);
}
