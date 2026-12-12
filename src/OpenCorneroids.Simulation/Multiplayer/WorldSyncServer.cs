// Ours: server-authoritative world snapshot chunker, live delta broadcaster, container/console/combat coordinator (Godot-free).
// Multiplayer is server-authoritative, as in the original: the server owns sv_ cvars, world grids, containers (push on
// open/change, no locking, last write wins), console occupancy, combat/damage, and the exported save snapshot.

using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>
/// Server-side authoritative world-sync coordinator layered atop <see cref="ServerSession"/>.
/// Streams chunked <see cref="WorldSnapshot"/> transfers and <c>sv_</c> cvars to joining clients, validates
/// block/player/container/console requests, broadcasts authoritative deltas, and exports save-ready snapshots.
/// </summary>
public sealed class WorldSyncServer : IDisposable
{
    public const float DefaultMaxHealth = 100f;
    public const float DefaultMaxPower = 100f;
    public const int DefaultContainerSlots = 35;

    sealed class MutableGrid
    {
        public readonly int Size;
        public readonly List<int> Palette;
        public readonly Dictionary<int, ushort> BlockIdToPalette = new();
        public readonly ushort[] Cells;
        public readonly Dictionary<Int3, int> Turned = new();

        public MutableGrid(int size, IReadOnlyList<int> palette, ushort[] cells, IReadOnlyList<TurnedCell> turned)
        {
            Size = size;
            Palette = new List<int>(palette);
            for (int i = 0; i < Palette.Count; i++)
                BlockIdToPalette.TryAdd(Palette[i], (ushort)i);
            Cells = (ushort[])cells.Clone();
            for (int i = 0; i < turned.Count; i++)
            {
                var t = turned[i];
                if (Orientation.IsValidIndex(t.Orientation) && t.Orientation != 0 && WorldSnapshot.InGrid(t.Cell, size))
                    Turned[t.Cell] = t.Orientation;
            }
        }

        public bool InBounds(Int3 cell) => WorldSnapshot.InGrid(cell, Size);

        public int GetBlockId(Int3 cell)
        {
            if (!InBounds(cell)) return WorldSnapshot.AirBlockId;
            ushort idx = Cells[WorldSnapshot.CellIndex(Size, cell.X, cell.Y, cell.Z)];
            return idx < Palette.Count ? Palette[idx] : WorldSnapshot.AirBlockId;
        }

        public int GetOrientation(Int3 cell) =>
            Turned.TryGetValue(cell, out int orient) ? orient : 0;

        public bool TrySetBlock(Int3 cell, int blockId, int orientation)
        {
            if (!InBounds(cell)) return false;
            int flatIndex = WorldSnapshot.CellIndex(Size, cell.X, cell.Y, cell.Z);

            if (blockId == WorldSnapshot.AirBlockId)
            {
                Cells[flatIndex] = WorldSnapshot.Air;
                Turned.Remove(cell);
                return true;
            }

            if (blockId < 0 || !Orientation.IsValidIndex(orientation))
                return false;

            if (!BlockIdToPalette.TryGetValue(blockId, out ushort paletteIdx))
            {
                if (Palette.Count >= WorldSaveFormat.MaxPaletteEntries)
                    return false;
                paletteIdx = (ushort)Palette.Count;
                Palette.Add(blockId);
                BlockIdToPalette[blockId] = paletteIdx;
            }

            Cells[flatIndex] = paletteIdx;
            if (orientation == 0)
                Turned.Remove(cell);
            else
                Turned[cell] = orientation;
            return true;
        }

        public TurnedCell[] ExportTurned() =>
            Turned.OrderBy(kv => kv.Key.Z).ThenBy(kv => kv.Key.Y).ThenBy(kv => kv.Key.X)
                .Select(kv => new TurnedCell(kv.Key, kv.Value))
                .ToArray();
    }

    sealed class MutableShip
    {
        public readonly int ShipId;
        public readonly MutableGrid Grid;
        public readonly ShipSnapshot Template;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 LinearVelocity;
        public Vector3 AngularVelocity;

        public MutableShip(int shipId, ShipSnapshot source)
        {
            ShipId = shipId;
            Template = source;
            Grid = new MutableGrid(source.Size, source.Palette, source.Cells, source.Turned);
            Position = source.Position;
            Rotation = ClientPredictionBuffer.NormalizeOrIdentity(source.Rotation);
            LinearVelocity = source.LinearVelocity;
            AngularVelocity = source.AngularVelocity;
        }
    }

    readonly ServerSession _session;
    readonly WorldSnapshot _template;
    readonly CvarStore? _cvars;
    readonly int _snapshotChunkBytes;

    readonly MutableGrid _staticGrid;
    readonly List<MutableShip> _ships = new();
    readonly Dictionary<int, PlayerNetState> _playerStates = new();
    readonly Dictionary<GridCellKey, ItemStack?[]> _containers = new();
    readonly Dictionary<GridCellKey, int> _containerRevisions = new();
    readonly Dictionary<GridCellKey, HashSet<int>> _containerSubscribers = new();
    readonly Dictionary<GridCellKey, int> _consoleOccupants = new();
    readonly Dictionary<int, GridCellKey> _playerConsoleSeat = new();

    readonly Action<int, MessageType, ReadOnlyMemory<byte>>? _previousAppHandler;

    uint _nextTransferId = 1;
    double _playerBroadcastIntervalSeconds;
    double _nextPlayerBroadcastAtSeconds;
    bool _disposed;

    public WorldSyncServer(
        ServerSession session,
        WorldSnapshot initialWorld,
        CvarStore? cvars = null,
        int snapshotChunkBytes = WorldSnapshotChunker.DefaultChunkBytes,
        double playerBroadcastIntervalSeconds = 0.05)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(initialWorld);
        if (snapshotChunkBytes is < 1 or > WorldSnapshotChunker.MaxChunkBytes)
            throw new ArgumentOutOfRangeException(nameof(snapshotChunkBytes));

        _session = session;
        _template = initialWorld;
        _cvars = cvars;
        _snapshotChunkBytes = snapshotChunkBytes;
        _playerBroadcastIntervalSeconds = Math.Max(0.0, playerBroadcastIntervalSeconds);
        _nextPlayerBroadcastAtSeconds = _playerBroadcastIntervalSeconds;

        _staticGrid = new MutableGrid(initialWorld.Size, initialWorld.Palette, initialWorld.Cells, initialWorld.Turned);
        SeedContainers(NetWorldIds.StaticWorldGridId, initialWorld.Containers);

        for (int i = 0; i < initialWorld.Ships.Count; i++)
        {
            int shipId = i + 1;
            var ship = new MutableShip(shipId, initialWorld.Ships[i]);
            _ships.Add(ship);
            SeedContainers(shipId, initialWorld.Ships[i].Containers);
        }

        _previousAppHandler = _session.OnAppMessage;
        _session.OnAppMessage = HandleAppMessage;
        _session.PlayerJoined += OnPlayerJoined;
        _session.PlayerLeft += OnPlayerLeft;
        if (_cvars is not null)
            _cvars.Changed += OnServerCvarChanged;
    }

    public ServerSession Session => _session;

    public int ShipCount => _ships.Count;

    /// <summary>Optional reach cap (metres) enforced on client block place/remove requests when set.</summary>
    public float? MaxBuildReach { get; set; }

    /// <summary>Default slot count for newly opened containers not previously present in the snapshot.</summary>
    public int DefaultContainerSlotCount { get; set; } = DefaultContainerSlots;

    /// <summary>Optional resolver returning slot count for a newly opened container at <c>(gridId, cell)</c>.</summary>
    public Func<int, Int3, int>? ContainerSlotCountResolver { get; set; }

    /// <summary>Optional callback to validate client block placements against itemset/inventory/solidity rules.</summary>
    public Func<int, BlockPlaceRequestMessage, bool>? ValidateBlockPlace { get; set; }

    /// <summary>Optional callback to validate client block removals against drill/solidity rules.</summary>
    public Func<int, BlockRemoveRequestMessage, bool>? ValidateBlockRemove { get; set; }

    /// <summary>Optional server-side movement validator/clamper invoked on each <see cref="PlayerInputMessage"/>.</summary>
    public Func<int, PlayerInputMessage, PlayerNetState, PlayerNetState>? ValidatePlayerInput { get; set; }

    /// <summary>Authoritative live states for all connected players.</summary>
    public IReadOnlyDictionary<int, PlayerNetState> PlayerStates => _playerStates;

    /// <summary>Current console occupancy map (<c>(gridId, cell) -&gt; playerId</c>).</summary>
    public IReadOnlyDictionary<GridCellKey, int> ConsoleOccupants => _consoleOccupants;

    public event Action<BlockDeltaMessage>? BlockChanged;
    public event Action<int, PlayerNetState>? PlayerInputReceived;
    public event Action<ContainerSyncMessage>? ContainerChanged;
    public event Action<ConsoleSeatStateMessage>? ConsoleSeatChanged;
    public event Action<PlayerDamageMessage>? PlayerDamaged;
    public event Action<PlayerDeathMessage>? PlayerDied;
    public event Action<PlayerRespawnMessage>? PlayerRespawned;

    /// <summary>Polls the underlying session and ticks periodic player-state broadcasts.</summary>
    public void Tick(double dtSeconds)
    {
        if (_disposed || !_session.IsRunning) return;
        _session.Tick(dtSeconds);

        if (_playerBroadcastIntervalSeconds > 0.0 &&
            _session.ElapsedSeconds >= _nextPlayerBroadcastAtSeconds)
        {
            if (_playerStates.Count > 0)
                BroadcastPlayerStates();
            while (_nextPlayerBroadcastAtSeconds <= _session.ElapsedSeconds)
                _nextPlayerBroadcastAtSeconds += _playerBroadcastIntervalSeconds;
        }
    }

    public bool IsInBounds(int gridId, Int3 cell) =>
        TryGetGrid(gridId, out var grid) && grid!.InBounds(cell);

    public int GetBlockAt(int gridId, Int3 cell) =>
        TryGetGrid(gridId, out var grid) ? grid!.GetBlockId(cell) : WorldSnapshot.AirBlockId;

    public int GetOrientationAt(int gridId, Int3 cell) =>
        TryGetGrid(gridId, out var grid) ? grid!.GetOrientation(cell) : 0;

    public bool TryGetPlayerState(int playerId, out PlayerNetState state) =>
        _playerStates.TryGetValue(playerId, out state);

    public int GetConsoleOccupant(int gridId, Int3 cell) =>
        _consoleOccupants.TryGetValue(new GridCellKey(gridId, cell), out int occ) ? occ : 0;

    public IReadOnlyList<ItemStack?>? GetContainerSlots(int gridId, Int3 cell) =>
        _containers.TryGetValue(new GridCellKey(gridId, cell), out var slots) ? CloneSlots(slots) : null;

    /// <summary>
    /// Exports a complete, save-ready <see cref="WorldSnapshot"/> incorporating every authoritative block edit,
    /// ship transform update, container modification, and current <c>sv_</c> cvar rule.
    /// </summary>
    public WorldSnapshot ExportSnapshot(DateTimeOffset? savedAt = null)
    {
        var ships = new ShipSnapshot[_ships.Count];
        for (int i = 0; i < _ships.Count; i++)
        {
            var s = _ships[i];
            ships[i] = s.Template with
            {
                Position = s.Position,
                Rotation = ClientPredictionBuffer.NormalizeOrIdentity(s.Rotation),
                LinearVelocity = s.LinearVelocity,
                AngularVelocity = s.AngularVelocity,
                Palette = s.Grid.Palette.ToArray(),
                Cells = (ushort[])s.Grid.Cells.Clone(),
                Turned = s.Grid.ExportTurned(),
                Containers = ExportContainersForGrid(s.ShipId),
            };
        }

        IReadOnlyDictionary<string, string> rules = _cvars is not null
            ? _cvars.Export(CvarFlags.World)
            : new Dictionary<string, string>(_template.Rules, StringComparer.Ordinal);

        return _template with
        {
            SavedAt = savedAt ?? _template.SavedAt,
            Palette = _staticGrid.Palette.ToArray(),
            Cells = (ushort[])_staticGrid.Cells.Clone(),
            Turned = _staticGrid.ExportTurned(),
            Containers = ExportContainersForGrid(NetWorldIds.StaticWorldGridId),
            Ships = ships,
            Rules = rules,
            CheatsUsed = _cvars?.CheatsUsed ?? _template.CheatsUsed,
        };
    }

    /// <summary>
    /// Authoritatively sets (or removes, when <paramref name="blockId"/> is <see cref="WorldSnapshot.AirBlockId"/>)
    /// a block on <paramref name="gridId"/> and broadcasts <see cref="BlockDeltaMessage"/> to all players.
    /// </summary>
    public bool TrySetBlock(int gridId, Int3 cell, int blockId, int orientation = 0, int actorPlayerId = 0)
    {
        if (!TryGetGrid(gridId, out var grid) || !grid!.InBounds(cell))
            return false;

        int safeOrientation = blockId == WorldSnapshot.AirBlockId ? 0 : orientation;
        if (!grid.TrySetBlock(cell, blockId, safeOrientation))
            return false;

        if (blockId == WorldSnapshot.AirBlockId)
            OnBlockRemovedCleanup(gridId, cell);
        else if (actorPlayerId > 0)
            _session.RecordBlockPlaced(actorPlayerId, 1);

        var delta = new BlockDeltaMessage(gridId, cell, blockId, safeOrientation, Math.Max(0, actorPlayerId), _session.ServerTick);
        _session.BroadcastRaw(delta.Encode(), NetChannel.Reliable);
        BlockChanged?.Invoke(delta);
        return true;
    }

    /// <summary>Updates authoritative ship transform and broadcasts <see cref="ShipMotionMessage"/> on <see cref="NetChannel.Unreliable"/>.</summary>
    public bool PublishShipMotion(
        int shipId,
        Vector3 position,
        Quaternion rotation,
        Vector3 linearVelocity,
        Vector3 angularVelocity)
    {
        if (shipId < 1 || shipId > _ships.Count)
            return false;
        if (!VectorMath.IsFinite(position) || !VectorMath.IsFinite(linearVelocity) || !VectorMath.IsFinite(angularVelocity))
            return false;

        Quaternion safeRot = ClientPredictionBuffer.NormalizeOrIdentity(rotation);
        var ship = _ships[shipId - 1];
        ship.Position = position;
        ship.Rotation = safeRot;
        ship.LinearVelocity = linearVelocity;
        ship.AngularVelocity = angularVelocity;

        var msg = new ShipMotionMessage(shipId, position, safeRot, linearVelocity, angularVelocity, _session.ServerTick);
        _session.BroadcastRaw(msg.Encode(), NetChannel.Unreliable);
        return true;
    }

    /// <summary>Broadcasts all connected players' authoritative states on <see cref="NetChannel.Unreliable"/>.</summary>
    public void BroadcastPlayerStates()
    {
        if (!_session.IsRunning || _playerStates.Count == 0) return;

        var states = _playerStates.Values.OrderBy(p => p.PlayerId).ToArray();
        var batch = new PlayerStateBatchMessage(_session.ServerTick, states);
        _session.BroadcastRaw(batch.Encode(), NetChannel.Unreliable);
    }

    public void BroadcastFloatingItems(IReadOnlyList<FloatingItemEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (!_session.IsRunning || entries.Count == 0) return;
        var msg = new FloatingItemSyncMessage(_session.ServerTick, entries);
        _session.BroadcastRaw(msg.Encode(), NetChannel.Reliable);
    }

    public void BroadcastProjectileSpawn(ProjectileSpawnMessage spawn)
    {
        ArgumentNullException.ThrowIfNull(spawn);
        if (!_session.IsRunning) return;
        _session.BroadcastRaw(spawn.Encode(), NetChannel.Reliable);
    }

    public void BroadcastProjectileHit(ProjectileHitMessage hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        if (!_session.IsRunning) return;
        _session.BroadcastRaw(hit.Encode(), NetChannel.Reliable);
    }

    public void BroadcastCreatures(IReadOnlyList<CreatureNetState> creatures)
    {
        ArgumentNullException.ThrowIfNull(creatures);
        if (!_session.IsRunning) return;
        var msg = new CreatureSyncMessage(_session.ServerTick, creatures);
        _session.BroadcastRaw(msg.Encode(), NetChannel.Unreliable);
    }

    /// <summary>
    /// Applies authoritative damage to <paramref name="targetPlayerId"/>, ejects them from any console seat
    /// (as in the original), broadcasts <see cref="PlayerDamageMessage"/>, and triggers death + scoreboard update at 0 HP.
    /// </summary>
    public bool ApplyPlayerDamage(
        int targetPlayerId,
        float rawDamage,
        float appliedDamage,
        Vector3 impulse,
        string source,
        int attackerPlayerId = 0)
    {
        if (!_session.IsRunning || !_playerStates.TryGetValue(targetPlayerId, out var current))
            return false;
        if (!float.IsFinite(rawDamage) || !float.IsFinite(appliedDamage) || rawDamage < 0f || appliedDamage < 0f)
            return false;

        Vector3 safeImpulse = VectorMath.FiniteOrZero(impulse);
        string safeSource = NetSessionRules.SanitizeReason(source);
        if (safeSource.Length > NetWorldIds.MaxDamageSourceLength)
            safeSource = safeSource[..NetWorldIds.MaxDamageSourceLength];

        // Taking any damage throws a seated player out of their console, as in the original.
        if (appliedDamage > 0f)
        {
            VacateConsoleForPlayer(targetPlayerId);
            current = _playerStates[targetPlayerId];
        }

        bool wasDead = current.Flags.HasFlag(PlayerNetFlags.Dead);
        float nextHealth = MathF.Max(0f, current.Health - appliedDamage);
        PlayerNetFlags nextFlags = nextHealth <= 0f ? current.Flags | PlayerNetFlags.Dead : current.Flags;

        var updated = current with
        {
            Health = nextHealth,
            Velocity = current.Velocity + safeImpulse,
            Flags = nextFlags,
        };
        _playerStates[targetPlayerId] = updated;

        var dmgMsg = new PlayerDamageMessage(
            targetPlayerId,
            Math.Max(0, attackerPlayerId),
            rawDamage,
            appliedDamage,
            nextHealth,
            safeImpulse,
            safeSource);
        _session.BroadcastRaw(dmgMsg.Encode(), NetChannel.Reliable);
        PlayerDamaged?.Invoke(dmgMsg);

        if (!wasDead && nextHealth <= 0f)
        {
            _session.RecordPlayerDeath(targetPlayerId, 1);
            _session.BroadcastScoreboard();

            var deathMsg = new PlayerDeathMessage(
                targetPlayerId,
                Math.Max(0, attackerPlayerId),
                updated.Position,
                safeSource);
            _session.BroadcastRaw(deathMsg.Encode(), NetChannel.Reliable);
            PlayerDied?.Invoke(deathMsg);
        }

        return true;
    }

    /// <summary>Respawns a player at an authoritative pose with restored suit health and power.</summary>
    public bool RespawnPlayer(
        int playerId,
        Vector3 position,
        Quaternion lookOrientation,
        float health = DefaultMaxHealth,
        float power = DefaultMaxPower)
    {
        if (!_session.IsRunning || !_playerStates.TryGetValue(playerId, out var current))
            return false;

        Vector3 safePos = VectorMath.FiniteOrZero(position);
        Quaternion safeLook = ClientPredictionBuffer.NormalizeOrIdentity(lookOrientation);
        float safeHealth = float.IsFinite(health) ? MathF.Max(1f, health) : DefaultMaxHealth;
        float safePower = float.IsFinite(power) ? MathF.Max(0f, power) : DefaultMaxPower;

        VacateConsoleForPlayer(playerId);

        var updated = current with
        {
            Position = safePos,
            LookOrientation = safeLook,
            Velocity = Vector3.Zero,
            Health = safeHealth,
            Power = safePower,
            Flags = current.Flags & ~(PlayerNetFlags.Dead | PlayerNetFlags.Seated),
            BoardedShipId = 0,
        };
        _playerStates[playerId] = updated;

        var msg = new PlayerRespawnMessage(playerId, safePos, safeLook, safeHealth, safePower);
        _session.BroadcastRaw(msg.Encode(), NetChannel.Reliable);
        PlayerRespawned?.Invoke(msg);
        return true;
    }

    /// <summary>Broadcasts all current authoritative <c>sv_</c> cvar values to connected clients.</summary>
    public void BroadcastCvars()
    {
        if (!_session.IsRunning) return;
        byte[] packet = BuildCvarSyncMessage().Encode();
        _session.BroadcastRaw(packet, NetChannel.Reliable);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.PlayerJoined -= OnPlayerJoined;
        _session.PlayerLeft -= OnPlayerLeft;
        if (_cvars is not null)
            _cvars.Changed -= OnServerCvarChanged;
        if (_session.OnAppMessage == HandleAppMessage)
            _session.OnAppMessage = _previousAppHandler;
    }

    void OnPlayerJoined(ServerPlayer player)
    {
        // Initialize authoritative player state at world spawn pose
        var spawnPose = _template.Player;
        Quaternion spawnLook = Quaternion.CreateFromYawPitchRoll(spawnPose.Yaw, spawnPose.Pitch, spawnPose.Roll);
        float startHealth = _template.Suit is { } suit ? (float)Math.Max(1.0, suit.Health) : DefaultMaxHealth;
        float startPower = _template.Suit is { } suitP ? (float)Math.Max(0.0, suitP.Power) : DefaultMaxPower;

        _playerStates[player.PlayerId] = new PlayerNetState(
            player.PlayerId,
            LastAckedSeq: 0,
            Position: spawnPose.Position,
            LookOrientation: ClientPredictionBuffer.NormalizeOrIdentity(spawnLook),
            Velocity: Vector3.Zero,
            Health: startHealth,
            Power: startPower,
            Flags: PlayerNetFlags.None,
            BoardedShipId: 0);

        // Stream full chunked world snapshot + authoritative sv_ cvars reliably to the joining client
        var snapshot = ExportSnapshot();
        uint transferId = _nextTransferId++;
        if (_nextTransferId == 0) _nextTransferId = 1;

        var transfer = WorldSnapshotChunker.CreateTransfer(transferId, snapshot, _snapshotChunkBytes);
        _session.SendRawToPlayer(player.PlayerId, transfer.Begin.Encode(), NetChannel.Reliable);
        for (int i = 0; i < transfer.Chunks.Count; i++)
            _session.SendRawToPlayer(player.PlayerId, transfer.Chunks[i].Encode(), NetChannel.Reliable);
        _session.SendRawToPlayer(player.PlayerId, transfer.End.Encode(), NetChannel.Reliable);

        _session.SendRawToPlayer(player.PlayerId, BuildCvarSyncMessage().Encode(), NetChannel.Reliable);

        // Sync current occupied console seats to the joining player
        foreach (var (key, occupant) in _consoleOccupants)
        {
            var seatMsg = new ConsoleSeatStateMessage(key.GridId, key.Cell, occupant);
            _session.SendRawToPlayer(player.PlayerId, seatMsg.Encode(), NetChannel.Reliable);
        }

        BroadcastPlayerStates();
    }

    void OnPlayerLeft(ServerPlayer player, string reason)
    {
        _playerStates.Remove(player.PlayerId);
        VacateConsoleForPlayer(player.PlayerId);

        foreach (var subs in _containerSubscribers.Values)
            subs.Remove(player.PlayerId);
    }

    void OnServerCvarChanged(Cvar cvar, double _)
    {
        if (_session.IsRunning && cvar.Flags.HasFlag(CvarFlags.World))
            BroadcastCvars();
    }

    void HandleAppMessage(int playerId, MessageType type, ReadOnlyMemory<byte> payload)
    {
        switch (type)
        {
            case MessageType.BlockPlaceRequest:
                HandleBlockPlaceRequest(playerId, BlockPlaceRequestMessage.Read(new NetBinaryReader(payload)));
                return;

            case MessageType.BlockRemoveRequest:
                HandleBlockRemoveRequest(playerId, BlockRemoveRequestMessage.Read(new NetBinaryReader(payload)));
                return;

            case MessageType.PlayerInput:
                HandlePlayerInput(playerId, PlayerInputMessage.Read(new NetBinaryReader(payload)));
                return;

            case MessageType.ContainerOpenRequest:
                HandleContainerOpen(playerId, ContainerOpenRequestMessage.Read(new NetBinaryReader(payload)));
                return;

            case MessageType.ContainerSync:
                HandleContainerWrite(playerId, ContainerSyncMessage.Read(new NetBinaryReader(payload)));
                return;

            case MessageType.ContainerClose:
                HandleContainerClose(playerId, ContainerCloseMessage.Read(new NetBinaryReader(payload)));
                return;

            case MessageType.ConsoleSeatRequest:
                HandleConsoleSeatRequest(playerId, ConsoleSeatRequestMessage.Read(new NetBinaryReader(payload)));
                return;

            // Server-only world messages sent by a client are protocol violations.
            case MessageType.SnapshotBegin:
            case MessageType.SnapshotChunk:
            case MessageType.SnapshotEnd:
            case MessageType.CvarSync:
            case MessageType.BlockDelta:
            case MessageType.ShipMotion:
            case MessageType.PlayerStateBatch:
            case MessageType.FloatingItemSync:
            case MessageType.ProjectileSpawn:
            case MessageType.ProjectileHit:
            case MessageType.CreatureSync:
            case MessageType.PlayerDamage:
            case MessageType.PlayerDeath:
            case MessageType.PlayerRespawn:
            case MessageType.ConsoleSeatState:
                throw new NetProtocolException($"Client {playerId} sent server-only world message {type}.");

            default:
                _previousAppHandler?.Invoke(playerId, type, payload);
                return;
        }
    }

    void HandleBlockPlaceRequest(int playerId, BlockPlaceRequestMessage req)
    {
        if (!TryGetGrid(req.GridId, out var grid) || !grid!.InBounds(req.Cell))
            return;

        if (!IsWithinReach(playerId, req.GridId, req.Cell))
        {
            SendCorrectiveBlockDelta(playerId, req.GridId, req.Cell, grid);
            return;
        }

        // Cannot overwrite an already-occupied cell
        if (grid.GetBlockId(req.Cell) != WorldSnapshot.AirBlockId)
        {
            SendCorrectiveBlockDelta(playerId, req.GridId, req.Cell, grid);
            return;
        }

        if (ValidateBlockPlace is not null && !ValidateBlockPlace(playerId, req))
        {
            SendCorrectiveBlockDelta(playerId, req.GridId, req.Cell, grid);
            return;
        }

        TrySetBlock(req.GridId, req.Cell, req.BlockId, req.Orientation, actorPlayerId: playerId);
    }

    void HandleBlockRemoveRequest(int playerId, BlockRemoveRequestMessage req)
    {
        if (!TryGetGrid(req.GridId, out var grid) || !grid!.InBounds(req.Cell))
            return;

        if (!IsWithinReach(playerId, req.GridId, req.Cell))
        {
            SendCorrectiveBlockDelta(playerId, req.GridId, req.Cell, grid);
            return;
        }

        if (grid.GetBlockId(req.Cell) == WorldSnapshot.AirBlockId)
            return;

        if (ValidateBlockRemove is not null && !ValidateBlockRemove(playerId, req))
        {
            SendCorrectiveBlockDelta(playerId, req.GridId, req.Cell, grid);
            return;
        }

        TrySetBlock(req.GridId, req.Cell, WorldSnapshot.AirBlockId, 0, actorPlayerId: playerId);
    }

    void SendCorrectiveBlockDelta(int playerId, int gridId, Int3 cell, MutableGrid grid)
    {
        int currentBlock = grid.GetBlockId(cell);
        int currentOrient = currentBlock == WorldSnapshot.AirBlockId ? 0 : grid.GetOrientation(cell);
        var correction = new BlockDeltaMessage(gridId, cell, currentBlock, currentOrient, 0, _session.ServerTick);
        _session.SendRawToPlayer(playerId, correction.Encode(), NetChannel.Reliable);
    }

    void HandlePlayerInput(int playerId, PlayerInputMessage input)
    {
        if (!_playerStates.TryGetValue(playerId, out var current))
            return;

        // Ignore out-of-order stale unreliable packets
        if (input.InputSeq != 0 && input.InputSeq < current.LastAckedSeq)
            return;

        // Validate boarded ship exists; clamp to 0 if invalid
        int boardedShipId = input.BoardedShipId <= _ships.Count ? input.BoardedShipId : 0;

        // Server owns Dead and Seated flags; client only supplies movement/cosmetic flags
        const PlayerNetFlags serverOwnedFlags = PlayerNetFlags.Dead | PlayerNetFlags.Seated;
        PlayerNetFlags mergedFlags = (current.Flags & serverOwnedFlags) | (input.Flags & ~serverOwnedFlags);

        PlayerNetState proposed;
        if (current.Flags.HasFlag(PlayerNetFlags.Dead))
        {
            proposed = current with { LastAckedSeq = input.InputSeq };
        }
        else
        {
            proposed = current with
            {
                LastAckedSeq = input.InputSeq,
                Position = input.Position,
                LookOrientation = ClientPredictionBuffer.NormalizeOrIdentity(input.LookOrientation),
                Velocity = input.Velocity,
                Flags = mergedFlags,
                BoardedShipId = boardedShipId,
            };
        }

        if (ValidatePlayerInput is not null)
            proposed = ValidatePlayerInput(playerId, input, proposed);

        _playerStates[playerId] = proposed;
        PlayerInputReceived?.Invoke(playerId, proposed);
    }

    // Containers: no locking; push full slot blob on open and on every change; last write wins (as in the original).
    void HandleContainerOpen(int playerId, ContainerOpenRequestMessage req)
    {
        if (!IsInBounds(req.GridId, req.Cell))
            return;

        var key = new GridCellKey(req.GridId, req.Cell);
        if (!_containerSubscribers.TryGetValue(key, out var subs))
        {
            subs = new HashSet<int>();
            _containerSubscribers[key] = subs;
        }
        subs.Add(playerId);

        if (!_containers.TryGetValue(key, out var slots))
        {
            int slotCount = Math.Clamp(
                ContainerSlotCountResolver?.Invoke(req.GridId, req.Cell) ?? DefaultContainerSlotCount,
                1,
                WorldSaveFormat.MaxContainerSlots);
            slots = new ItemStack?[slotCount];
            _containers[key] = slots;
            _containerRevisions[key] = 0;
        }

        int rev = _containerRevisions.GetValueOrDefault(key, 0);
        var sync = new ContainerSyncMessage(req.GridId, req.Cell, rev, CloneSlots(slots));
        _session.SendRawToPlayer(playerId, sync.Encode(), NetChannel.Reliable);
    }

    void HandleContainerWrite(int playerId, ContainerSyncMessage update)
    {
        if (!IsInBounds(update.GridId, update.Cell))
            return;

        var key = new GridCellKey(update.GridId, update.Cell);
        ItemStack?[] nextSlots = CloneSlots(update.Slots);
        _containers[key] = nextSlots;

        int nextRevision = _containerRevisions.GetValueOrDefault(key, 0) + 1;
        _containerRevisions[key] = nextRevision;

        if (!_containerSubscribers.TryGetValue(key, out var subs))
        {
            subs = new HashSet<int>();
            _containerSubscribers[key] = subs;
        }
        subs.Add(playerId);

        var push = new ContainerSyncMessage(update.GridId, update.Cell, nextRevision, CloneSlots(nextSlots));
        byte[] packet = push.Encode();
        foreach (int subscriberId in subs.OrderBy(id => id))
            _session.SendRawToPlayer(subscriberId, packet, NetChannel.Reliable);

        ContainerChanged?.Invoke(push);
    }

    void HandleContainerClose(int playerId, ContainerCloseMessage close)
    {
        var key = new GridCellKey(close.GridId, close.Cell);
        if (_containerSubscribers.TryGetValue(key, out var subs))
        {
            subs.Remove(playerId);
            if (subs.Count == 0)
                _containerSubscribers.Remove(key);
        }
    }

    void HandleConsoleSeatRequest(int playerId, ConsoleSeatRequestMessage req)
    {
        if (!IsInBounds(req.GridId, req.Cell))
            return;

        var key = new GridCellKey(req.GridId, req.Cell);

        if (!req.Sit)
        {
            if (_consoleOccupants.TryGetValue(key, out int occ) && occ == playerId)
                VacateConsoleKey(key);
            return;
        }

        // Dead players cannot sit at consoles
        if (_playerStates.TryGetValue(playerId, out var pState) && pState.Flags.HasFlag(PlayerNetFlags.Dead))
            return;

        // Already occupied by another player -> push authoritative occupancy back to requester
        if (_consoleOccupants.TryGetValue(key, out int existingOccupant) && existingOccupant != playerId)
        {
            var denied = new ConsoleSeatStateMessage(req.GridId, req.Cell, existingOccupant);
            _session.SendRawToPlayer(playerId, denied.Encode(), NetChannel.Reliable);
            return;
        }

        if (existingOccupant == playerId)
            return;

        // Vacate any previous seat occupied by this player
        VacateConsoleForPlayer(playerId);

        _consoleOccupants[key] = playerId;
        _playerConsoleSeat[playerId] = key;
        if (_playerStates.TryGetValue(playerId, out var ps))
            _playerStates[playerId] = ps with { Flags = ps.Flags | PlayerNetFlags.Seated, Velocity = Vector3.Zero };

        var occupied = new ConsoleSeatStateMessage(req.GridId, req.Cell, playerId);
        _session.BroadcastRaw(occupied.Encode(), NetChannel.Reliable);
        ConsoleSeatChanged?.Invoke(occupied);
    }

    void OnBlockRemovedCleanup(int gridId, Int3 cell)
    {
        var key = new GridCellKey(gridId, cell);
        _containers.Remove(key);
        _containerRevisions.Remove(key);
        _containerSubscribers.Remove(key);

        if (_consoleOccupants.ContainsKey(key))
            VacateConsoleKey(key);
    }

    void VacateConsoleForPlayer(int playerId)
    {
        if (_playerConsoleSeat.TryGetValue(playerId, out var key))
            VacateConsoleKey(key);
    }

    void VacateConsoleKey(GridCellKey key)
    {
        if (!_consoleOccupants.Remove(key, out int previousOccupant))
            return;

        _playerConsoleSeat.Remove(previousOccupant);
        if (_playerStates.TryGetValue(previousOccupant, out var ps))
            _playerStates[previousOccupant] = ps with { Flags = ps.Flags & ~PlayerNetFlags.Seated };

        var vacated = new ConsoleSeatStateMessage(key.GridId, key.Cell, 0);
        _session.BroadcastRaw(vacated.Encode(), NetChannel.Reliable);
        ConsoleSeatChanged?.Invoke(vacated);
    }

    bool IsWithinReach(int playerId, int gridId, Int3 cell)
    {
        if (MaxBuildReach is not { } maxReach || maxReach <= 0f)
            return true;
        if (!_playerStates.TryGetValue(playerId, out var ps))
            return true;

        Vector3 cellCenter = new(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f);
        Vector3 worldCenter = gridId == NetWorldIds.StaticWorldGridId
            ? cellCenter
            : _ships[gridId - 1].Position + Vector3.Transform(cellCenter, _ships[gridId - 1].Rotation);

        return Vector3.Distance(ps.Position, worldCenter) <= maxReach;
    }

    bool TryGetGrid(int gridId, out MutableGrid? grid)
    {
        if (gridId == NetWorldIds.StaticWorldGridId)
        {
            grid = _staticGrid;
            return true;
        }
        if (gridId >= 1 && gridId <= _ships.Count)
        {
            grid = _ships[gridId - 1].Grid;
            return true;
        }
        grid = null;
        return false;
    }

    void SeedContainers(int gridId, IReadOnlyList<SavedContainer> containers)
    {
        for (int i = 0; i < containers.Count; i++)
        {
            var c = containers[i];
            var key = new GridCellKey(gridId, c.Cell);
            _containers[key] = CloneSlots(c.Slots);
            _containerRevisions[key] = 0;
        }
    }

    SavedContainer[] ExportContainersForGrid(int gridId)
    {
        var list = new List<SavedContainer>();
        foreach (var (key, slots) in _containers)
        {
            if (key.GridId != gridId) continue;
            if (!HasAnyItem(slots)) continue;
            list.Add(new SavedContainer(key.Cell, CloneSlots(slots)));
        }
        list.Sort((a, b) =>
        {
            int cmp = a.Cell.Z.CompareTo(b.Cell.Z);
            if (cmp != 0) return cmp;
            cmp = a.Cell.Y.CompareTo(b.Cell.Y);
            return cmp != 0 ? cmp : a.Cell.X.CompareTo(b.Cell.X);
        });
        return list.ToArray();
    }

    CvarSyncMessage BuildCvarSyncMessage()
    {
        IReadOnlyDictionary<string, string> values = _cvars is not null
            ? _cvars.Export(CvarFlags.World)
            : new Dictionary<string, string>(_template.Rules, StringComparer.Ordinal);
        return new CvarSyncMessage(values);
    }

    static ItemStack?[] CloneSlots(IReadOnlyList<ItemStack?> source)
    {
        var copy = new ItemStack?[source.Count];
        for (int i = 0; i < source.Count; i++)
        {
            var s = source[i];
            copy[i] = s is { Quantity: > 0 } ? new ItemStack(s.ItemId, s.Quantity) : null;
        }
        return copy;
    }

    static bool HasAnyItem(ItemStack?[] slots)
    {
        for (int i = 0; i < slots.Length; i++)
            if (slots[i] is { Quantity: > 0 })
                return true;
        return false;
    }
}
