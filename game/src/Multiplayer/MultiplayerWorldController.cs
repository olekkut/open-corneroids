// Ours: Godot-side listen-server and remote-client multiplayer coordinator attached to WorldView.

using System.Text;
using Godot;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Content.Vfs;
using OpenCorneroids.Game.Settings;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Multiplayer;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;
using OpenCorneroids.Simulation.Shapes;
using Num = System.Numerics;
using Orientation = OpenCorneroids.Simulation.Shapes.Orientation;

namespace OpenCorneroids.Game.Multiplayer;

/// <summary>Active networking role of a <see cref="MultiplayerWorldController"/>.</summary>
public enum MultiplayerRole
{
    None = 0,
    Host = 1,
    Client = 2,
}

/// <summary>
/// Attached to <see cref="WorldView"/> to coordinate either a listen server (<c>--host[=port]</c>) or a connected
/// remote client (<c>--connect=addr[:port]</c>). Bridges live voxel/ship/container/seat/player events with
/// <see cref="WorldSyncServer"/> / <see cref="WorldSyncClient"/> and renders remote players via
/// <see cref="RemotePlayerAvatar"/> + <see cref="RemotePlayerInterpolator"/>.
/// </summary>
public partial class MultiplayerWorldController : Node3D
{
    const double MotionSendIntervalSeconds = 0.05; // 20 Hz ship/player motion sync
    const int MaxChatLogEntries = 200;

    WorldView? _world;
    IContentSource? _contentView;
    AstronautVisualAssets? _astronautAssets;
    readonly Dictionary<int, RemotePlayerAvatar> _avatars = new();
    readonly List<ChatMessagePacket> _chatLog = new();

    // Host-side state
    ENetServerTransport? _serverTransport;
    ServerSession? _serverSession;
    WorldSyncServer? _syncServer;
    RemotePlayerInterpolator? _hostInterpolator;

    // Client-side state
    ENetClientTransport? _clientTransport;
    ClientSession? _clientSession;
    WorldSyncClient? _syncClient;
    string _remoteEndpoint = string.Empty;

    // Open container tracking (client last-write-wins sync)
    int _openContainerGridId = -1;
    Int3 _openContainerCell;
    Inventory? _openContainerInventory;

    double _motionAccumulator;
    bool _applyingRemoteDelta;
    bool _applyingRemoteContainer;
    bool _cvarSubscribed;
    bool _shuttingDown;

    public MultiplayerRole Role { get; private set; } = MultiplayerRole.None;

    public bool IsActive => Role != MultiplayerRole.None;

    /// <summary>True while hosting or connected to a multiplayer session.</summary>
    public bool IsMultiplayer => IsActive;

    public bool IsHost => Role == MultiplayerRole.Host && _serverSession?.IsRunning == true;

    public bool IsRemoteClient => Role == MultiplayerRole.Client;

    public ServerSession? ServerSession => _serverSession;

    public ClientSession? ClientSession => _clientSession;

    public WorldSyncServer? SyncServer => _syncServer;

    public WorldSyncClient? SyncClient => _syncClient;

    public string RemoteEndpoint => _remoteEndpoint;

    public IReadOnlyList<ChatMessagePacket> ChatHistory => _chatLog;

    public IReadOnlyList<ScoreboardEntry> Scoreboard =>
        Role switch
        {
            MultiplayerRole.Host when _serverSession is not null => _serverSession.BuildScoreboard().Entries,
            MultiplayerRole.Client when _clientSession is not null => _clientSession.Scoreboard,
            _ => [],
        };

    public event Action<ChatMessagePacket>? ChatReceived;
    public event Action<string>? DisconnectedFromServer;

    /// <summary>Starts a listen server on <paramref name="port"/> hosting <paramref name="world"/>.</summary>
    public bool StartHost(WorldView world, IContentSource? contentView, int port, out string? error)
    {
        ArgumentNullException.ThrowIfNull(world);
        Shutdown("Restarting multiplayer session");

        _world = world;
        _contentView = contentView;
        _shuttingDown = false;

        var cvars = GameSettings.Cvars;
        cvars.ServerRulesLocked = false;
        int maxPlayers = cvars.Int(Cvars.MaxPlayers);
        string itemsetHash = NetItemsetHash.Compute(world.Itemset);
        WorldSnapshot initialSnapshot = world.ToSnapshot();

        ENetServerTransport? transport = null;
        ServerSession? session = null;
        WorldSyncServer? syncServer = null;
        try
        {
            transport = new ENetServerTransport();
            session = new ServerSession(transport, itemsetHash, maxPlayers);
            syncServer = new WorldSyncServer(session, initialSnapshot, cvars)
            {
                ValidateBlockPlace = (_, req) => world.Itemset.ItemsByBlockId.ContainsKey(req.BlockId),
                ContainerSlotCountResolver = (gridId, cell) => ResolveContainerSlotCount(gridId, cell),
            };

            session.PlayerJoined += OnHostPlayerJoined;
            session.PlayerLeft += OnHostPlayerLeft;
            session.ChatReceived += OnSessionChatReceived;
            session.DiagnosticLogged += OnServerDiagnostic;
            syncServer.BlockChanged += OnHostBlockChanged;
            syncServer.PlayerInputReceived += OnHostPlayerInputReceived;
            syncServer.ContainerChanged += OnHostContainerChanged;
            syncServer.ConsoleSeatChanged += OnHostConsoleSeatChanged;

            session.Start(port);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            GD.PushError($"[server] Failed to start listen server on UDP port {port}: {ex.Message}");
            syncServer?.Dispose();
            session?.Dispose();
            transport?.Dispose();
            return false;
        }

        _serverTransport = transport;
        _serverSession = session;
        _syncServer = syncServer;
        _hostInterpolator = new RemotePlayerInterpolator(cvars.Float(Cvars.Interp));
        _astronautAssets = AstronautVisualAssets.Load(contentView);
        SubscribeCvars();

        Role = MultiplayerRole.Host;
        error = null;
        GD.Print(FormattableString.Invariant(
            $"[server] Listen server listening on UDP port {session.Port} (world '{world.Info.Name}', max_players={maxPlayers}, hash={itemsetHash})"));
        world.Flash($"Hosting on UDP port {session.Port}");
        return true;
    }

    /// <summary>
    /// Attaches an already-handshaked client stack (after initial world snapshot download) to <paramref name="world"/>.
    /// Takes ownership of <paramref name="transport"/>, <paramref name="session"/>, and <paramref name="syncClient"/>.
    /// </summary>
    public void AttachClient(
        WorldView world,
        IContentSource? contentView,
        ENetClientTransport transport,
        ClientSession session,
        WorldSyncClient syncClient,
        string remoteEndpoint)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(syncClient);

        Shutdown("Switching multiplayer session");

        _world = world;
        _contentView = contentView;
        _clientTransport = transport;
        _clientSession = session;
        _syncClient = syncClient;
        _remoteEndpoint = remoteEndpoint;
        _shuttingDown = false;
        Role = MultiplayerRole.Client;

        // Re-apply server sv_ rules after WorldView.SetupAsync imported the snapshot's saved rules.
        if (syncClient.LatestServerCvars.Count > 0)
            GameSettings.Cvars.ApplyServerCvars(syncClient.LatestServerCvars);
        GameSettings.Cvars.ServerRulesLocked = true;

        _astronautAssets = AstronautVisualAssets.Load(contentView);
        SubscribeCvars();

        session.PlayerJoined += OnClientPlayerJoined;
        session.PlayerLeft += OnClientPlayerLeft;
        session.ChatReceived += OnSessionChatReceived;
        session.Kicked += OnClientKicked;
        session.Disconnected += OnClientDisconnected;
        session.DiagnosticLogged += OnClientDiagnostic;

        syncClient.BlockDeltaReceived += OnClientBlockDelta;
        syncClient.ShipMotionReceived += OnClientShipMotion;
        syncClient.PlayerStateBatchReceived += OnClientPlayerStateBatch;
        syncClient.FloatingItemSyncReceived += OnClientFloatingItemSync;
        syncClient.ProjectileSpawnReceived += OnClientProjectileSpawn;
        syncClient.PlayerDamageReceived += OnClientPlayerDamage;
        syncClient.PlayerDeathReceived += OnClientPlayerDeath;
        syncClient.PlayerRespawnReceived += OnClientPlayerRespawn;
        syncClient.ContainerSyncReceived += OnClientContainerSync;
        syncClient.ConsoleSeatStateReceived += OnClientConsoleSeatState;

        // Spawn avatars for players already on the server when we joined.
        foreach (var p in session.Players)
        {
            if (p.PlayerId != session.LocalPlayerId)
                EnsureAvatar(p.PlayerId, p.Name);
        }

        // Copy any chat already received during join.
        foreach (var msg in session.ChatHistory)
            AppendChatLog(msg);

        GD.Print($"[client] Entered multiplayer world '{world.Info.Name}' on {_remoteEndpoint} as '{session.AssignedName}' (#{session.LocalPlayerId})");
        world.Flash($"Connected to {_remoteEndpoint} as {session.AssignedName}");
    }

    /// <summary>Notifies multiplayer sync that the local player placed a block on <paramref name="grid"/>.</summary>
    public void NotifyLocalBlockPlaced(BlockGrid grid, Vector3I cell, ushort block, Orientation orientation)
    {
        if (!IsActive || _applyingRemoteDelta || _world is null) return;
        int gridId = ResolveGridId(grid);
        if (gridId < 0) return;

        int blockId = grid.Palette.BlockIdOf(block);
        if (Role == MultiplayerRole.Host && _syncServer is not null)
        {
            _syncServer.TrySetBlock(gridId, cell.ToInt3(), blockId, orientation.Index, actorPlayerId: 0);
        }
        else if (Role == MultiplayerRole.Client && _syncClient is not null)
        {
            _syncClient.RequestPlaceBlock(gridId, cell.ToInt3(), blockId, orientation.Index);
        }
    }

    /// <summary>Notifies multiplayer sync that a block was broken on <paramref name="target"/>.</summary>
    public void NotifyLocalBlockBroken(BlockTarget target)
    {
        if (!IsActive || _applyingRemoteDelta || _world is null) return;
        int gridId = ResolveGridId(target.Grid);
        if (gridId < 0) return;

        Int3 cell = target.Object?.Origin ?? target.Cell.ToInt3();
        if (Role == MultiplayerRole.Host && _syncServer is not null)
        {
            _syncServer.TrySetBlock(gridId, cell, WorldSnapshot.AirBlockId, 0, actorPlayerId: 0);
        }
        else if (Role == MultiplayerRole.Client && _syncClient is not null)
        {
            _syncClient.RequestRemoveBlock(gridId, cell);
        }
    }

    /// <summary>Subscribes a locally opened container to last-write-wins multiplayer sync.</summary>
    public void NotifyLocalContainerOpened(BlockGrid grid, Int3 cell, Inventory container)
    {
        if (Role != MultiplayerRole.Client || _syncClient is null) return;
        DetachOpenContainer(sendClose: true);

        int gridId = ResolveGridId(grid);
        if (gridId < 0) return;

        _openContainerGridId = gridId;
        _openContainerCell = cell;
        _openContainerInventory = container;
        container.Changed += OnLocalOpenContainerChanged;
        _syncClient.RequestOpenContainer(gridId, cell);
    }

    /// <summary>Notifies the server that the locally open container window closed.</summary>
    public void NotifyLocalContainerClosed() => DetachOpenContainer(sendClose: true);

    /// <summary>Notifies the server that the local client sat at or stood up from a ship console.</summary>
    public void NotifyLocalConsoleSeat(BlockGrid grid, Int3 cell, bool sit)
    {
        if (Role != MultiplayerRole.Client || _syncClient is null) return;
        int gridId = ResolveGridId(grid);
        if (gridId < 0) return;
        _syncClient.RequestConsoleSeat(gridId, cell, sit);
    }

    /// <summary>Sends a chat message as host or connected client.</summary>
    public string SendChat(string message)
    {
        string clean = NetSessionRules.SanitizeChatText(message);
        if (clean.Length == 0)
            return "Chat message cannot be empty.";

        if (Role == MultiplayerRole.Host && _serverSession is { IsRunning: true })
        {
            string hostName = GameSettings.Cvars.GetString(Cvars.PlayerName);
            var sent = _serverSession.SendServerChat(hostName, clean);
            return sent is not null ? $"[Chat] {sent.SenderName}: {sent.Text}" : "Server is not running.";
        }

        if (Role == MultiplayerRole.Client && _clientSession is { IsJoined: true })
        {
            return _clientSession.SendChat(clean)
                ? $"[Chat] {_clientSession.AssignedName}: {clean}"
                : "Could not send chat message.";
        }

        return "Chat is only available in multiplayer.";
    }

    /// <summary>Kicks a player by name or ID when hosting a listen server.</summary>
    public string Kick(string target, string? reason)
    {
        if (Role != MultiplayerRole.Host || _serverSession is not { IsRunning: true })
            return "Only the server host can kick players.";

        string kickReason = string.IsNullOrWhiteSpace(reason) ? "Kicked by host" : reason.Trim();
        return _serverSession.KickPlayer(target, kickReason)
            ? $"Kicked '{target}' ({kickReason})."
            : $"No connected player matches '{target}'.";
    }

    /// <summary>Returns human-readable multiplayer status lines for console <c>status</c>, or null when offline.</summary>
    public string? NetworkStatus()
    {
        if (Role == MultiplayerRole.Host && _serverSession is { IsRunning: true })
        {
            var sb = new StringBuilder();
            var players = _serverSession.Players;
            sb.Append(FormattableString.Invariant(
                $"Network: Hosting listen server on UDP port {_serverSession.Port} ({players.Count}/{_serverSession.MaxPlayers} remote players)"));
            if (players.Count > 0)
            {
                sb.Append('\n');
                sb.Append("Players: ");
                sb.Append(string.Join(", ", players.Select(p => FormattableString.Invariant($"{p.Name} (#{p.PlayerId}, {p.PingMs} ms)"))));
            }
            return sb.ToString();
        }

        if (Role == MultiplayerRole.Client && _clientSession is not null)
        {
            var sb = new StringBuilder();
            sb.Append(FormattableString.Invariant(
                $"Network: {_clientSession.State} to {_remoteEndpoint} as '{_clientSession.AssignedName}' (#{_clientSession.LocalPlayerId}, ping {_clientSession.PingMs} ms)"));
            var players = _clientSession.Players;
            if (players.Count > 0)
            {
                sb.Append('\n');
                sb.Append(FormattableString.Invariant($"Players ({players.Count}): "));
                sb.Append(string.Join(", ", players.Select(p => p.Name)));
            }
            return sb.ToString();
        }

        return null;
    }

    /// <summary>Disconnects from the current multiplayer session (or stops hosting a listen server).</summary>
    public string Disconnect(string reason = "Disconnected by player")
    {
        if (!IsActive)
            return "Not connected to a multiplayer session.";

        bool wasHost = Role == MultiplayerRole.Host;
        Shutdown(reason);
        return wasHost ? "Stopped hosting multiplayer server." : "Disconnected from multiplayer server.";
    }

    public override void _Process(double delta)
    {
        if (_shuttingDown || !IsActive || _world is null)
            return;

        double dt = Math.Clamp(double.IsFinite(delta) ? delta : 0.0, 0.0, ShipPhysics.MaxFrame);

        if (Role == MultiplayerRole.Host)
            ProcessHost(dt);
        else if (Role == MultiplayerRole.Client)
            ProcessClient(dt);
    }

    public override void _ExitTree()
    {
        Shutdown("World closed");
        base._ExitTree();
    }

    /// <summary>Cleanly shuts down all networking sessions, frees remote avatars, and disposes ENet and visual resources.</summary>
    public void Shutdown(string reason = "Shutdown")
    {
        if (_shuttingDown && !IsActive && _astronautAssets is null && _avatars.Count == 0)
            return;

        _shuttingDown = true;
        DetachOpenContainer(sendClose: Role == MultiplayerRole.Client && _clientSession?.IsJoined == true);
        UnsubscribeCvars();

        if (_syncServer is not null)
        {
            _syncServer.BlockChanged -= OnHostBlockChanged;
            _syncServer.PlayerInputReceived -= OnHostPlayerInputReceived;
            _syncServer.ContainerChanged -= OnHostContainerChanged;
            _syncServer.ConsoleSeatChanged -= OnHostConsoleSeatChanged;
            _syncServer.Dispose();
            _syncServer = null;
        }

        if (_serverSession is not null)
        {
            _serverSession.PlayerJoined -= OnHostPlayerJoined;
            _serverSession.PlayerLeft -= OnHostPlayerLeft;
            _serverSession.ChatReceived -= OnSessionChatReceived;
            _serverSession.DiagnosticLogged -= OnServerDiagnostic;
            _serverSession.Stop(reason);
            _serverSession.Dispose();
            _serverSession = null;
        }

        if (_serverTransport is not null)
        {
            _serverTransport.Flush();
            _serverTransport.Dispose();
            _serverTransport = null;
        }

        _hostInterpolator?.Clear();
        _hostInterpolator = null;

        if (_syncClient is not null)
        {
            _syncClient.BlockDeltaReceived -= OnClientBlockDelta;
            _syncClient.ShipMotionReceived -= OnClientShipMotion;
            _syncClient.PlayerStateBatchReceived -= OnClientPlayerStateBatch;
            _syncClient.FloatingItemSyncReceived -= OnClientFloatingItemSync;
            _syncClient.ProjectileSpawnReceived -= OnClientProjectileSpawn;
            _syncClient.PlayerDamageReceived -= OnClientPlayerDamage;
            _syncClient.PlayerDeathReceived -= OnClientPlayerDeath;
            _syncClient.PlayerRespawnReceived -= OnClientPlayerRespawn;
            _syncClient.ContainerSyncReceived -= OnClientContainerSync;
            _syncClient.ConsoleSeatStateReceived -= OnClientConsoleSeatState;
            _syncClient.Dispose();
            _syncClient = null;
        }

        if (_clientSession is not null)
        {
            _clientSession.PlayerJoined -= OnClientPlayerJoined;
            _clientSession.PlayerLeft -= OnClientPlayerLeft;
            _clientSession.ChatReceived -= OnSessionChatReceived;
            _clientSession.Kicked -= OnClientKicked;
            _clientSession.Disconnected -= OnClientDisconnected;
            _clientSession.DiagnosticLogged -= OnClientDiagnostic;
            if (_clientSession.State is ClientSessionState.Connecting or ClientSessionState.Handshaking or ClientSessionState.Connected)
                _clientSession.Disconnect(reason);
            _clientSession.Dispose();
            _clientSession = null;
        }

        if (_clientTransport is not null)
        {
            _clientTransport.Flush();
            _clientTransport.Dispose();
            _clientTransport = null;
        }

        if (Role == MultiplayerRole.Client)
            GameSettings.Cvars.ServerRulesLocked = false;

        ClearAvatars();
        _astronautAssets?.Dispose();
        _astronautAssets = null;
        _remoteEndpoint = string.Empty;
        Role = MultiplayerRole.None;
    }

    // ---- Host frame loop & callbacks ----

    void ProcessHost(double dt)
    {
        if (_serverSession is null || _syncServer is null || _world is null)
            return;

        _serverSession.Poll();
        _syncServer.Tick(dt);

        _motionAccumulator += dt;
        if (_motionAccumulator >= MotionSendIntervalSeconds)
        {
            _motionAccumulator = 0.0;
            PublishHostShips();
        }

        if (_hostInterpolator is not null)
            UpdateRemoteAvatars(_hostInterpolator, _serverSession.ElapsedSeconds);
    }

    void PublishHostShips()
    {
        if (_syncServer is null || _world is null || _serverSession is null || _serverSession.PlayerCount == 0)
            return;

        var ships = _world.Grids.Ships;
        int count = Math.Min(ships.Count, _syncServer.ShipCount);
        for (int i = 0; i < count; i++)
        {
            var ship = ships[i];
            if (!GodotObject.IsInstanceValid(ship)) continue;
            var q = ship.Transform.Basis.Orthonormalized().GetRotationQuaternion().Normalized();
            _syncServer.PublishShipMotion(
                shipId: i + 1,
                ship.Position.ToNumerics(),
                q.ToNumerics(),
                ship.LinearVelocity.ToNumerics(),
                ship.AngularVelocity.ToNumerics());
        }
    }

    void OnHostPlayerJoined(ServerPlayer player)
    {
        GD.Print($"[server] Player '{player.Name}' (#{player.PlayerId}) joined");
        EnsureAvatar(player.PlayerId, player.Name);
        if (_syncServer is not null && _syncServer.TryGetPlayerState(player.PlayerId, out var initial))
            _hostInterpolator?.PushSnapshot(_serverSession?.ElapsedSeconds ?? 0.0, initial);
        _world?.Flash($"{player.Name} joined");
    }

    void OnHostPlayerLeft(ServerPlayer player, string reason)
    {
        GD.Print($"[server] Player '{player.Name}' (#{player.PlayerId}) disconnected ({reason})");
        RemoveAvatar(player.PlayerId);
        _hostInterpolator?.RemovePlayer(player.PlayerId);
        _world?.Flash($"{player.Name} left ({reason})");
    }

    void OnHostPlayerInputReceived(int playerId, PlayerNetState state)
    {
        if (_serverSession is null) return;
        _hostInterpolator?.PushSnapshot(_serverSession.ElapsedSeconds, state);
    }

    void OnHostBlockChanged(BlockDeltaMessage delta)
    {
        string action = delta.IsRemoval ? "removed" : FormattableString.Invariant($"placed blockId={delta.BlockId} orient={delta.Orientation}");
        GD.Print(FormattableString.Invariant(
            $"[server] Block delta grid={delta.GridId} cell=({delta.Cell.X},{delta.Cell.Y},{delta.Cell.Z}) {action} by player #{delta.ActorPlayerId}"));

        // Apply remote client edits directly into the host's live WorldView so host sees and saves them.
        if (delta.ActorPlayerId > 0)
            ApplyBlockDeltaToWorld(delta);
    }

    void OnHostContainerChanged(ContainerSyncMessage sync) => ApplyContainerSlotsToWorld(sync);

    void OnHostConsoleSeatChanged(ConsoleSeatStateMessage seat)
    {
        GD.Print(FormattableString.Invariant(
            $"[server] Console seat grid={seat.GridId} cell=({seat.Cell.X},{seat.Cell.Y},{seat.Cell.Z}) occupant=#{seat.OccupantPlayerId}"));
    }

    void OnServerDiagnostic(string message) => GD.PushWarning($"[server] {message}");

    // ---- Client frame loop & callbacks ----

    void ProcessClient(double dt)
    {
        if (_clientSession is null || _syncClient is null || _world is null)
            return;

        _clientSession.Poll();
        _clientSession.Tick(dt);

        if (!_clientSession.IsJoined)
            return;

        _motionAccumulator += dt;
        if (_motionAccumulator >= MotionSendIntervalSeconds)
        {
            _motionAccumulator = 0.0;
            SendLocalPlayerInput();
        }

        UpdateRemoteAvatars(_syncClient.Interpolator, _clientSession.ElapsedSeconds);
    }

    void SendLocalPlayerInput()
    {
        if (_syncClient is null || _world is null || !GodotObject.IsInstanceValid(_world.Player))
            return;

        var player = _world.Player;
        var pos = player.GlobalPosition.ToNumerics();
        var look = player.GlobalTransform.Basis.Orthonormalized().GetRotationQuaternion().Normalized().ToNumerics();
        var vel = player.WorldVelocity.ToNumerics();
        var flags = PlayerNetFlags.None;
        if (player.IsDead) flags |= PlayerNetFlags.Dead;
        if (player.PilotShip is not null) flags |= PlayerNetFlags.Seated;

        int boardedShipId = 0;
        if (player.PilotShip is { } piloted)
            boardedShipId = Math.Max(0, ResolveGridId(piloted));

        _syncClient.SendPlayerInput(pos, look, vel, flags, boardedShipId);
    }

    void OnClientPlayerJoined(PlayerInfo info)
    {
        if (_clientSession is not null && info.PlayerId == _clientSession.LocalPlayerId)
            return;

        GD.Print($"[client] Player '{info.Name}' (#{info.PlayerId}) joined");
        EnsureAvatar(info.PlayerId, info.Name);
        _world?.Flash($"{info.Name} joined");
    }

    void OnClientPlayerLeft(PlayerLeftMessage msg)
    {
        GD.Print($"[client] Player '{msg.Name}' (#{msg.PlayerId}) disconnected ({msg.Reason})");
        RemoveAvatar(msg.PlayerId);
        _world?.Flash($"{msg.Name} left ({msg.Reason})");
    }

    void OnClientBlockDelta(BlockDeltaMessage delta)
    {
        string action = delta.IsRemoval ? "removed" : FormattableString.Invariant($"placed blockId={delta.BlockId} orient={delta.Orientation}");
        GD.Print(FormattableString.Invariant(
            $"[client] Block delta grid={delta.GridId} cell=({delta.Cell.X},{delta.Cell.Y},{delta.Cell.Z}) {action} by player #{delta.ActorPlayerId}"));
        ApplyBlockDeltaToWorld(delta);
    }

    void OnClientShipMotion(ShipMotionMessage motion)
    {
        if (_world is null) return;
        int index = motion.ShipId - 1;
        if (index < 0 || index >= _world.Grids.Ships.Count)
            return;

        var ship = _world.Grids.Ships[index];
        if (!GodotObject.IsInstanceValid(ship)) return;

        var q = motion.Rotation.ToGodot();
        if (q.LengthSquared() < 1e-8f) q = Quaternion.Identity;
        else q = q.Normalized();

        ship.Transform = new Transform3D(new Basis(q), motion.Position.ToGodot());
        ship.LinearVelocity = motion.LinearVelocity.ToGodot();
        ship.AngularVelocity = motion.AngularVelocity.ToGodot();
    }

    void OnClientPlayerStateBatch(PlayerStateBatchMessage batch)
    {
        if (_world is null || _clientSession is null || _syncClient is null || !GodotObject.IsInstanceValid(_world.Player))
            return;

        int localId = _clientSession.LocalPlayerId;
        for (int i = 0; i < batch.Players.Count; i++)
        {
            var state = batch.Players[i];
            if (state.PlayerId == localId)
            {
                var player = _world.Player;
                var reconciled = _syncClient.Prediction.Reconcile(
                    state,
                    player.GlobalPosition.ToNumerics(),
                    player.GlobalTransform.Basis.Orthonormalized().GetRotationQuaternion().Normalized().ToNumerics(),
                    player.WorldVelocity.ToNumerics());

                if (reconciled.Corrected && reconciled.Snapped)
                {
                    player.GlobalPosition = reconciled.ResolvedPosition.ToGodot();
                    player.Motor.Velocity = reconciled.ResolvedVelocity.ToGodot();
                }
            }
            else if (!_avatars.ContainsKey(state.PlayerId))
            {
                string name = FormattableString.Invariant($"Player {state.PlayerId}");
                foreach (var p in _clientSession.Players)
                {
                    if (p.PlayerId == state.PlayerId)
                    {
                        name = p.Name;
                        break;
                    }
                }
                EnsureAvatar(state.PlayerId, name);
            }
        }
    }

    void OnClientFloatingItemSync(FloatingItemSyncMessage msg)
    {
        if (_world is null || _world.Creative) return;
        foreach (var entry in msg.Entries)
        {
            if (entry.Action == FloatingItemAction.Spawn && entry.Quantity > 0)
                _world.SpawnNetworkFloatingItem(entry.ItemId, entry.Quantity, entry.Position.ToGodot(), entry.Velocity.ToGodot());
        }
    }

    void OnClientProjectileSpawn(ProjectileSpawnMessage msg)
    {
        if (_world is null || _clientSession is null || msg.ShooterPlayerId == _clientSession.LocalPlayerId)
            return;

        _world.SpawnNetworkProjectile(msg.ProjectileDefId, msg.Origin.ToGodot(), msg.Velocity.ToGodot());
    }

    void OnClientPlayerDamage(PlayerDamageMessage msg)
    {
        if (_world is null || _clientSession is null || msg.TargetPlayerId != _clientSession.LocalPlayerId)
            return;

        if (msg.AppliedDamage > 0f && GodotObject.IsInstanceValid(_world.Player))
        {
            _world.Player.Motor.Velocity += msg.Impulse.ToGodot();
            if (_world.Player.Mode.Vulnerable)
                _world.Player.Mode.TakeDamage(msg.RawDamage);
        }
    }

    void OnClientPlayerDeath(PlayerDeathMessage msg)
    {
        if (_clientSession is null) return;
        if (msg.PlayerId != _clientSession.LocalPlayerId)
        {
            if (_avatars.TryGetValue(msg.PlayerId, out var avatar))
                avatar.SetDead(true);
            return;
        }

        if (_world is not null && GodotObject.IsInstanceValid(_world.Player))
            _world.Player.NoticeDeath();
    }

    void OnClientPlayerRespawn(PlayerRespawnMessage msg)
    {
        if (_clientSession is null) return;
        if (msg.PlayerId != _clientSession.LocalPlayerId)
        {
            if (_avatars.TryGetValue(msg.PlayerId, out var avatar))
            {
                avatar.SetPose(msg.Position, msg.LookOrientation);
                avatar.SetDead(false);
            }
            return;
        }

        if (_world is not null && GodotObject.IsInstanceValid(_world.Player))
        {
            if (_world.Player.IsDead)
                _world.Player.Respawn();
            _world.Player.TeleportTo(msg.Position.ToGodot());
        }
    }

    void OnClientContainerSync(ContainerSyncMessage msg) => ApplyContainerSlotsToWorld(msg);

    void OnClientConsoleSeatState(ConsoleSeatStateMessage msg)
    {
        if (_world is null || _clientSession is null || !GodotObject.IsInstanceValid(_world.Player))
            return;

        if (msg.IsOccupied && msg.OccupantPlayerId != _clientSession.LocalPlayerId && _world.Player.PilotShip is { } ship)
        {
            int shipGridId = ResolveGridId(ship);
            if (shipGridId == msg.GridId)
                _world.Player.StandUp("Console is occupied by another player", warning: true);
        }
    }

    void OnClientKicked(string reason)
    {
        GD.Print($"[client] Kicked from {_remoteEndpoint}: {reason}");
        GameSettings.Cvars.ServerRulesLocked = false;
        _world?.Flash($"Kicked: {reason}", warning: true, seconds: 6);
        DisconnectedFromServer?.Invoke($"Kicked: {reason}");
    }

    void OnClientDisconnected(string reason)
    {
        GD.Print($"[client] Disconnected from {_remoteEndpoint}: {reason}");
        GameSettings.Cvars.ServerRulesLocked = false;
        _world?.Flash($"Disconnected: {reason}", warning: true, seconds: 6);
        DisconnectedFromServer?.Invoke(reason);
    }

    void OnClientDiagnostic(string message) => GD.PushWarning($"[client] {message}");

    void OnSessionChatReceived(ChatMessagePacket msg)
    {
        GD.Print($"[chat] {msg.SenderName}: {msg.Text}");
        AppendChatLog(msg);
        ChatReceived?.Invoke(msg);
        _world?.Flash($"[Chat] {msg.SenderName}: {msg.Text}", warning: false, seconds: 5);
    }

    // ---- Shared world & avatar helpers ----

    void ApplyBlockDeltaToWorld(BlockDeltaMessage delta)
    {
        if (_world is null) return;
        BlockGrid? grid = TryResolveGrid(delta.GridId);
        if (grid is null || !GodotObject.IsInstanceValid(grid))
            return;

        var cell = delta.Cell.ToGodot();
        if (!grid.InGrid(cell))
            return;

        _applyingRemoteDelta = true;
        try
        {
            if (delta.IsRemoval)
            {
                if (grid.ObjectAtOrigin(cell) is { } obj)
                    _world.Grids.Break(new BlockTarget(grid, obj.Origin.ToGodot(), obj));
                else if (grid.ObjectAt(cell) is { } hitObj)
                    _world.Grids.Break(new BlockTarget(grid, hitObj.Origin.ToGodot(), hitObj));
                else if (grid.Get(cell) != BlockPalette.Air)
                    _world.Grids.Break(new BlockTarget(grid, cell, null));
                return;
            }

            if (grid.Palette.IndexOfBlockId(delta.BlockId) is not { } paletteIdx)
                return;

            var orientation = Orientation.FromIndex(delta.Orientation);
            if (grid.Palette.IsObject(paletteIdx))
            {
                if (grid.ObjectAtOrigin(cell) is { } existing && existing.Block == paletteIdx && existing.Orientation == orientation)
                    return;
                if (grid.ObjectAtOrigin(cell) is { } other)
                    grid.RemoveObject(other);
                grid.AddObject(paletteIdx, delta.Cell, orientation);
            }
            else
            {
                if (grid.Get(cell) == paletteIdx && grid.TurnOf(cell) == orientation)
                    return;
                grid.Set(cell, paletteIdx, orientation);
            }
        }
        finally
        {
            _applyingRemoteDelta = false;
        }
    }

    void ApplyContainerSlotsToWorld(ContainerSyncMessage sync)
    {
        if (_world is null) return;
        BlockGrid? grid = TryResolveGrid(sync.GridId);
        if (grid is null || !GodotObject.IsInstanceValid(grid))
            return;

        Inventory? inv = grid.Containers.TryGet(sync.Cell);
        if (inv is null)
        {
            var cell = sync.Cell.ToGodot();
            ushort block = grid.ObjectAtOrigin(cell)?.Block ?? grid.Get(cell);
            if (block != BlockPalette.Air && grid.Palette.Item(block).Get<ContainerComponent>() is { } comp)
                inv = grid.OpenContainer(sync.Cell, comp);
        }

        if (inv is null) return;

        _applyingRemoteContainer = true;
        try
        {
            int count = Math.Min(inv.Slots.Count, sync.Slots.Count);
            for (int i = 0; i < count; i++)
                inv.SetSlot(i, sync.Slots[i]);
            for (int i = count; i < inv.Slots.Count; i++)
                inv.SetSlot(i, null);
        }
        finally
        {
            _applyingRemoteContainer = false;
        }
    }

    void OnLocalOpenContainerChanged()
    {
        if (_applyingRemoteContainer || Role != MultiplayerRole.Client || _syncClient is null || _openContainerInventory is null)
            return;

        _syncClient.SendContainerUpdate(_openContainerGridId, _openContainerCell, _openContainerInventory.Slots);
    }

    void DetachOpenContainer(bool sendClose)
    {
        if (_openContainerInventory is not null)
        {
            _openContainerInventory.Changed -= OnLocalOpenContainerChanged;
            if (sendClose && _openContainerGridId >= 0)
                _syncClient?.CloseContainer(_openContainerGridId, _openContainerCell);
        }

        _openContainerInventory = null;
        _openContainerGridId = -1;
        _openContainerCell = default;
    }

    int ResolveContainerSlotCount(int gridId, Int3 cell)
    {
        BlockGrid? grid = TryResolveGrid(gridId);
        if (grid is not null && GodotObject.IsInstanceValid(grid))
        {
            var gCell = cell.ToGodot();
            ushort block = grid.ObjectAtOrigin(gCell)?.Block ?? grid.Get(gCell);
            if (block != BlockPalette.Air && grid.Palette.Item(block).Get<ContainerComponent>() is { } comp)
                return ContainerRules.SlotCount(comp);
        }

        return WorldSyncServer.DefaultContainerSlots;
    }

    int ResolveGridId(BlockGrid grid)
    {
        if (_world is null) return -1;
        if (ReferenceEquals(grid, _world.Voxels))
            return NetWorldIds.StaticWorldGridId;

        var ships = _world.Grids.Ships;
        for (int i = 0; i < ships.Count; i++)
        {
            if (ReferenceEquals(ships[i], grid))
                return i + 1;
        }

        return -1;
    }

    BlockGrid? TryResolveGrid(int gridId)
    {
        if (_world is null) return null;
        if (gridId == NetWorldIds.StaticWorldGridId)
            return _world.Voxels;
        int shipIdx = gridId - 1;
        if (shipIdx >= 0 && shipIdx < _world.Grids.Ships.Count)
            return _world.Grids.Ships[shipIdx];
        return null;
    }

    RemotePlayerAvatar EnsureAvatar(int playerId, string displayName)
    {
        if (_avatars.TryGetValue(playerId, out var existing) && GodotObject.IsInstanceValid(existing))
        {
            existing.SetDisplayName(displayName);
            return existing;
        }

        _astronautAssets ??= AstronautVisualAssets.Load(_contentView);
        var avatar = new RemotePlayerAvatar { Name = FormattableString.Invariant($"RemotePlayer_{playerId}") };
        avatar.Setup(playerId, displayName, _astronautAssets);
        AddChild(avatar);
        _avatars[playerId] = avatar;
        return avatar;
    }

    void RemoveAvatar(int playerId)
    {
        if (_avatars.Remove(playerId, out var avatar))
        {
            if (GodotObject.IsInstanceValid(avatar))
                avatar.DetachVisualAssets();
            NodeLifetime.FreeSafely(avatar);
        }
    }

    void ClearAvatars()
    {
        foreach (var avatar in _avatars.Values)
        {
            if (GodotObject.IsInstanceValid(avatar))
                avatar.DetachVisualAssets();
            NodeLifetime.FreeSafely(avatar);
        }
        _avatars.Clear();
    }

    void UpdateRemoteAvatars(RemotePlayerInterpolator interpolator, double nowSeconds)
    {
        foreach (var (playerId, avatar) in _avatars)
        {
            if (!GodotObject.IsInstanceValid(avatar)) continue;
            if (!interpolator.TrySample(playerId, nowSeconds, out var pose)) continue;

            avatar.SetPose(pose.Position, pose.LookOrientation);
            avatar.SetDead(pose.Flags.HasFlag(PlayerNetFlags.Dead));
        }
    }

    void AppendChatLog(ChatMessagePacket msg)
    {
        if (_chatLog.Count >= MaxChatLogEntries)
            _chatLog.RemoveAt(0);
        _chatLog.Add(msg);
    }

    void SubscribeCvars()
    {
        if (_cvarSubscribed) return;
        GameSettings.Cvars.Changed += OnCvarChanged;
        _cvarSubscribed = true;
    }

    void UnsubscribeCvars()
    {
        if (!_cvarSubscribed) return;
        GameSettings.Cvars.Changed -= OnCvarChanged;
        _cvarSubscribed = false;
    }

    void OnCvarChanged(Cvar cvar, double value)
    {
        if (cvar == Cvars.Interp && _hostInterpolator is not null)
            _hostInterpolator.InterpolationDelaySeconds = value;
        else if (cvar == Cvars.MaxPlayers && _serverSession is not null)
            _serverSession.MaxPlayers = (int)Math.Round(value);
    }
}
