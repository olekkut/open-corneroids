// Ours: client-side world snapshot reassembler, sv_ cvar sync applier, delta dispatcher, prediction and interpolation host (Godot-free).

using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>
/// Client-side world-sync coordinator layered atop <see cref="ClientSession"/>.
/// Reassembles chunked <see cref="WorldSnapshot"/> transfers, applies and locks server <c>sv_</c> cvars,
/// feeds remote players into <see cref="RemotePlayerInterpolator"/>, tracks open containers and console seats,
/// and raises clean domain events for the rendering/gameplay layer.
/// </summary>
public sealed class WorldSyncClient : IDisposable
{
    readonly ClientSession _session;
    readonly CvarStore? _cvars;
    readonly Action<MessageType, ReadOnlyMemory<byte>>? _previousAppHandler;

    readonly Dictionary<int, PlayerNetState> _playerStates = new();
    readonly Dictionary<int, ShipMotionMessage> _shipMotions = new();
    readonly Dictionary<GridCellKey, ItemStack?[]> _openContainers = new();
    readonly Dictionary<GridCellKey, int> _containerRevisions = new();
    readonly Dictionary<GridCellKey, int> _consoleOccupants = new();
    readonly Dictionary<string, string> _latestServerCvars = new(StringComparer.Ordinal);

    bool _disposed;

    public WorldSyncClient(
        ClientSession session,
        CvarStore? cvars = null,
        int maxSnapshotBytes = WorldSnapshotAssembler.DefaultMaxSnapshotBytes)
    {
        ArgumentNullException.ThrowIfNull(session);

        _session = session;
        _cvars = cvars;
        SnapshotAssembler = new WorldSnapshotAssembler(maxSnapshotBytes);
        Prediction = new ClientPredictionBuffer();

        double initialInterp = _cvars is not null ? _cvars.Float(Cvars.Interp) : 0.1;
        Interpolator = new RemotePlayerInterpolator(initialInterp);

        _previousAppHandler = _session.OnAppMessage;
        _session.OnAppMessage = HandleAppMessage;
        _session.PlayerLeft += OnPlayerLeft;
        _session.Disconnected += OnSessionEnded;
        _session.Kicked += OnSessionEnded;
        _session.Rejected += OnSessionRejected;
        if (_cvars is not null)
            _cvars.Changed += OnClientCvarChanged;
    }

    public ClientSession Session => _session;

    public WorldSnapshotAssembler SnapshotAssembler { get; }

    public ClientPredictionBuffer Prediction { get; }

    public RemotePlayerInterpolator Interpolator { get; }

    public WorldSnapshot? LatestSnapshot { get; private set; }

    public bool HasSnapshot => LatestSnapshot is not null;

    public IReadOnlyDictionary<string, string> LatestServerCvars => _latestServerCvars;

    public IReadOnlyDictionary<int, PlayerNetState> PlayerStates => _playerStates;

    public PlayerNetState? LocalPlayerState =>
        _session.LocalPlayerId > 0 && _playerStates.TryGetValue(_session.LocalPlayerId, out var state)
            ? state
            : null;

    public IReadOnlyDictionary<int, ShipMotionMessage> ShipMotions => _shipMotions;

    public IReadOnlyDictionary<GridCellKey, int> ConsoleOccupants => _consoleOccupants;

    public IReadOnlyList<ItemStack?>? GetOpenContainerSlots(int gridId, Int3 cell) =>
        _openContainers.TryGetValue(new GridCellKey(gridId, cell), out var slots) ? slots : null;

    public int GetContainerRevision(int gridId, Int3 cell) =>
        _containerRevisions.GetValueOrDefault(new GridCellKey(gridId, cell), 0);

    public int GetConsoleOccupant(int gridId, Int3 cell) =>
        _consoleOccupants.GetValueOrDefault(new GridCellKey(gridId, cell), 0);

    public event Action<WorldSnapshot>? SnapshotReceived;
    public event Action<IReadOnlyDictionary<string, string>>? CvarsSynced;
    public event Action<BlockDeltaMessage>? BlockDeltaReceived;
    public event Action<ShipMotionMessage>? ShipMotionReceived;
    public event Action<PlayerStateBatchMessage>? PlayerStateBatchReceived;
    public event Action<FloatingItemSyncMessage>? FloatingItemSyncReceived;
    public event Action<ProjectileSpawnMessage>? ProjectileSpawnReceived;
    public event Action<ProjectileHitMessage>? ProjectileHitReceived;
    public event Action<CreatureSyncMessage>? CreatureSyncReceived;
    public event Action<PlayerDamageMessage>? PlayerDamageReceived;
    public event Action<PlayerDeathMessage>? PlayerDeathReceived;
    public event Action<PlayerRespawnMessage>? PlayerRespawnReceived;
    public event Action<ContainerSyncMessage>? ContainerSyncReceived;
    public event Action<ConsoleSeatStateMessage>? ConsoleSeatStateReceived;

    public bool RequestPlaceBlock(int gridId, Int3 cell, int blockId, int orientation = 0)
    {
        if (!_session.IsJoined) return false;
        var req = new BlockPlaceRequestMessage(gridId, cell, blockId, orientation);
        return _session.SendRawPacket(req.Encode(), NetChannel.Reliable);
    }

    public bool RequestRemoveBlock(int gridId, Int3 cell)
    {
        if (!_session.IsJoined) return false;
        var req = new BlockRemoveRequestMessage(gridId, cell);
        return _session.SendRawPacket(req.Encode(), NetChannel.Reliable);
    }

    /// <summary>Records local movement prediction and transmits <see cref="PlayerInputMessage"/> on <see cref="NetChannel.Unreliable"/>.</summary>
    public PlayerInputMessage? SendPlayerInput(
        Vector3 position,
        Quaternion lookOrientation,
        Vector3 velocity,
        PlayerNetFlags flags,
        int boardedShipId = 0)
    {
        if (!_session.IsJoined) return null;
        var input = Prediction.RecordLocalInput(_session.ElapsedSeconds, position, lookOrientation, velocity, flags, boardedShipId);
        return _session.SendRawPacket(input.Encode(), NetChannel.Unreliable) ? input : null;
    }

    public bool RequestOpenContainer(int gridId, Int3 cell)
    {
        if (!_session.IsJoined) return false;
        var req = new ContainerOpenRequestMessage(gridId, cell);
        return _session.SendRawPacket(req.Encode(), NetChannel.Reliable);
    }

    /// <summary>Sends full container slot contents to the server (last write wins, as in the original).</summary>
    public bool SendContainerUpdate(int gridId, Int3 cell, IReadOnlyList<ItemStack?> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        if (!_session.IsJoined) return false;

        int rev = GetContainerRevision(gridId, cell);
        var msg = new ContainerSyncMessage(gridId, cell, rev, slots);
        return _session.SendRawPacket(msg.Encode(), NetChannel.Reliable);
    }

    public bool CloseContainer(int gridId, Int3 cell)
    {
        var key = new GridCellKey(gridId, cell);
        _openContainers.Remove(key);
        _containerRevisions.Remove(key);

        if (!_session.IsJoined) return false;
        var msg = new ContainerCloseMessage(gridId, cell);
        return _session.SendRawPacket(msg.Encode(), NetChannel.Reliable);
    }

    public bool RequestConsoleSeat(int gridId, Int3 cell, bool sit)
    {
        if (!_session.IsJoined) return false;
        var msg = new ConsoleSeatRequestMessage(gridId, cell, sit);
        return _session.SendRawPacket(msg.Encode(), NetChannel.Reliable);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.PlayerLeft -= OnPlayerLeft;
        _session.Disconnected -= OnSessionEnded;
        _session.Kicked -= OnSessionEnded;
        _session.Rejected -= OnSessionRejected;
        if (_cvars is not null)
        {
            _cvars.Changed -= OnClientCvarChanged;
            _cvars.ServerRulesLocked = false;
        }
        if (_session.OnAppMessage == HandleAppMessage)
            _session.OnAppMessage = _previousAppHandler;
    }

    void HandleAppMessage(MessageType type, ReadOnlyMemory<byte> payload)
    {
        switch (type)
        {
            case MessageType.SnapshotBegin:
                SnapshotAssembler.Begin(SnapshotBeginMessage.Read(new NetBinaryReader(payload)));
                return;

            case MessageType.SnapshotChunk:
                SnapshotAssembler.AddChunk(SnapshotChunkMessage.Read(new NetBinaryReader(payload)));
                return;

            case MessageType.SnapshotEnd:
            {
                var snapshot = SnapshotAssembler.Complete(SnapshotEndMessage.Read(new NetBinaryReader(payload)));
                LatestSnapshot = snapshot;
                SnapshotReceived?.Invoke(snapshot);
                return;
            }

            case MessageType.CvarSync:
            {
                var msg = CvarSyncMessage.Read(new NetBinaryReader(payload));
                _latestServerCvars.Clear();
                foreach (var (k, v) in msg.ServerCvars)
                    _latestServerCvars[k] = v;

                if (_cvars is not null)
                {
                    _cvars.ApplyServerCvars(msg.ServerCvars);
                    _cvars.ServerRulesLocked = true;
                }

                CvarsSynced?.Invoke(_latestServerCvars);
                return;
            }

            case MessageType.BlockDelta:
            {
                var delta = BlockDeltaMessage.Read(new NetBinaryReader(payload));
                BlockDeltaReceived?.Invoke(delta);
                return;
            }

            case MessageType.ShipMotion:
            {
                var motion = ShipMotionMessage.Read(new NetBinaryReader(payload));
                _shipMotions[motion.ShipId] = motion;
                ShipMotionReceived?.Invoke(motion);
                return;
            }

            case MessageType.PlayerStateBatch:
            {
                var batch = PlayerStateBatchMessage.Read(new NetBinaryReader(payload));
                for (int i = 0; i < batch.Players.Count; i++)
                {
                    var state = batch.Players[i];
                    _playerStates[state.PlayerId] = state;
                    if (state.PlayerId != _session.LocalPlayerId)
                        Interpolator.PushSnapshot(_session.ElapsedSeconds, state);
                }

                PlayerStateBatchReceived?.Invoke(batch);
                return;
            }

            case MessageType.FloatingItemSync:
            {
                var msg = FloatingItemSyncMessage.Read(new NetBinaryReader(payload));
                FloatingItemSyncReceived?.Invoke(msg);
                return;
            }

            case MessageType.ProjectileSpawn:
            {
                var msg = ProjectileSpawnMessage.Read(new NetBinaryReader(payload));
                ProjectileSpawnReceived?.Invoke(msg);
                return;
            }

            case MessageType.ProjectileHit:
            {
                var msg = ProjectileHitMessage.Read(new NetBinaryReader(payload));
                ProjectileHitReceived?.Invoke(msg);
                return;
            }

            case MessageType.CreatureSync:
            {
                var msg = CreatureSyncMessage.Read(new NetBinaryReader(payload));
                CreatureSyncReceived?.Invoke(msg);
                return;
            }

            case MessageType.PlayerDamage:
            {
                var msg = PlayerDamageMessage.Read(new NetBinaryReader(payload));
                if (_playerStates.TryGetValue(msg.TargetPlayerId, out var existing))
                    _playerStates[msg.TargetPlayerId] = existing with { Health = msg.RemainingHealth };
                PlayerDamageReceived?.Invoke(msg);
                return;
            }

            case MessageType.PlayerDeath:
            {
                var msg = PlayerDeathMessage.Read(new NetBinaryReader(payload));
                if (_playerStates.TryGetValue(msg.PlayerId, out var existing))
                    _playerStates[msg.PlayerId] = existing with { Health = 0f, Flags = existing.Flags | PlayerNetFlags.Dead };
                if (msg.PlayerId == _session.LocalPlayerId)
                    Prediction.Clear();
                PlayerDeathReceived?.Invoke(msg);
                return;
            }

            case MessageType.PlayerRespawn:
            {
                var msg = PlayerRespawnMessage.Read(new NetBinaryReader(payload));
                if (_playerStates.TryGetValue(msg.PlayerId, out var existing))
                {
                    _playerStates[msg.PlayerId] = existing with
                    {
                        Position = msg.Position,
                        LookOrientation = msg.LookOrientation,
                        Velocity = Vector3.Zero,
                        Health = msg.Health,
                        Power = msg.Power,
                        Flags = existing.Flags & ~(PlayerNetFlags.Dead | PlayerNetFlags.Seated),
                        BoardedShipId = 0,
                    };
                }
                if (msg.PlayerId == _session.LocalPlayerId)
                    Prediction.Clear();
                PlayerRespawnReceived?.Invoke(msg);
                return;
            }

            case MessageType.ContainerSync:
            {
                var msg = ContainerSyncMessage.Read(new NetBinaryReader(payload));
                var key = new GridCellKey(msg.GridId, msg.Cell);
                var copy = new ItemStack?[msg.Slots.Count];
                for (int i = 0; i < msg.Slots.Count; i++)
                    copy[i] = msg.Slots[i];
                _openContainers[key] = copy;
                _containerRevisions[key] = msg.Revision;
                ContainerSyncReceived?.Invoke(msg);
                return;
            }

            case MessageType.ConsoleSeatState:
            {
                var msg = ConsoleSeatStateMessage.Read(new NetBinaryReader(payload));
                var key = new GridCellKey(msg.GridId, msg.Cell);
                if (msg.IsOccupied)
                    _consoleOccupants[key] = msg.OccupantPlayerId;
                else
                    _consoleOccupants.Remove(key);
                ConsoleSeatStateReceived?.Invoke(msg);
                return;
            }

            // Client-only request messages received from a server are protocol violations.
            case MessageType.BlockPlaceRequest:
            case MessageType.BlockRemoveRequest:
            case MessageType.PlayerInput:
            case MessageType.ContainerOpenRequest:
            case MessageType.ContainerClose:
            case MessageType.ConsoleSeatRequest:
                throw new NetProtocolException($"Server sent client-only world message {type}.");

            default:
                _previousAppHandler?.Invoke(type, payload);
                return;
        }
    }

    void OnPlayerLeft(PlayerLeftMessage msg)
    {
        _playerStates.Remove(msg.PlayerId);
        Interpolator.RemovePlayer(msg.PlayerId);

        List<GridCellKey>? vacated = null;
        foreach (var (key, occ) in _consoleOccupants)
        {
            if (occ == msg.PlayerId)
            {
                vacated ??= new List<GridCellKey>();
                vacated.Add(key);
            }
        }
        if (vacated is not null)
        {
            foreach (var key in vacated)
                _consoleOccupants.Remove(key);
        }
    }

    void OnSessionRejected(RejectReason _, string __) => ResetClientWorldState();

    void OnSessionEnded(string _) => ResetClientWorldState();

    void ResetClientWorldState()
    {
        SnapshotAssembler.Reset();
        Prediction.Clear();
        Interpolator.Clear();
        LatestSnapshot = null;
        _playerStates.Clear();
        _shipMotions.Clear();
        _openContainers.Clear();
        _containerRevisions.Clear();
        _consoleOccupants.Clear();
        _latestServerCvars.Clear();
        if (_cvars is not null)
            _cvars.ServerRulesLocked = false;
    }

    void OnClientCvarChanged(Cvar cvar, double value)
    {
        if (cvar == Cvars.Interp)
            Interpolator.InterpolationDelaySeconds = value;
    }
}
