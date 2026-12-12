// Ours: headless dedicated multiplayer server node driven by --server[=port] without menus, HUD, or 3D rendering.

using Godot;
using OpenCorneroids.Content;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Game.Persistence;
using OpenCorneroids.Game.Settings;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Multiplayer;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;
using OpenCorneroids.Simulation.Shapes;
using Num = System.Numerics;

namespace OpenCorneroids.Game.Multiplayer;

/// <summary>
/// Headless dedicated multiplayer server lifecycle node (<c>--server[=port]</c>).
/// Runs <see cref="ENetServerTransport"/>, <see cref="ServerSession"/>, and <see cref="WorldSyncServer"/>
/// directly over authoritative <see cref="WorldSnapshot"/> state without initializing menus, HUD, cameras, or meshes.
/// </summary>
public partial class DedicatedServerRunner : Node
{
    readonly record struct RockSpec(Vector3 Center, float Radius, AsteroidType Type);

    ENetServerTransport? _transport;
    ServerSession? _session;
    WorldSyncServer? _syncServer;
    ItemsetDef? _itemset;

    string _worldName = string.Empty;
    string? _savePath;
    bool _shouldSaveOnExit;
    float? _maxSeconds;
    int? _maxFrames;
    bool _quitAfterSave;

    double _elapsedSeconds;
    int _frames;
    bool _shuttingDown;

    public bool IsRunning => _session?.IsRunning == true;

    public int Port => _session?.Port ?? 0;

    public string ItemsetHash => _session?.ExpectedItemsetHash ?? string.Empty;

    /// <summary>
    /// Initializes world state, binds the ENet UDP port, and starts <see cref="ServerSession"/> +
    /// <see cref="WorldSyncServer"/>. Returns false (logging the reason) if setup fails.
    /// </summary>
    public bool Start(ContentLibrary library, GameArgs args)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(args);

        _maxSeconds = args.Seconds;
        _maxFrames = args.Frames;
        _quitAfterSave = args.QuitAfterSave;
        _shouldSaveOnExit = args.NewWorld is not null || args.Load is not null || args.QuitAfterSave;

        if (!ResolveWorldAndItemset(library, args, out var itemset, out var snapshot, out var savePath, out var error))
        {
            GD.PushError($"[server] Failed to initialize: {error}");
            return false;
        }

        _itemset = itemset;
        _worldName = snapshot.Name;
        _savePath = savePath;

        var cvars = GameSettings.Cvars;
        cvars.ServerRulesLocked = false;
        foreach (var problem in cvars.Import(snapshot.Rules, CvarFlags.World))
            GD.PushWarning($"[server] World rule warning for '{snapshot.Name}': {problem}");
        cvars.CheatsUsed = snapshot.CheatsUsed;

        int port = args.HostPort ?? cvars.Int(Cvars.Port);
        int maxPlayers = cvars.Int(Cvars.MaxPlayers);
        string itemsetHash = NetItemsetHash.Compute(itemset);

        ENetServerTransport? transport = null;
        ServerSession? session = null;
        WorldSyncServer? syncServer = null;
        try
        {
            transport = new ENetServerTransport();
            session = new ServerSession(transport, itemsetHash, maxPlayers);
            syncServer = new WorldSyncServer(session, snapshot, cvars)
            {
                ValidateBlockPlace = (_, req) => ValidateBlockPlace(req),
                ContainerSlotCountResolver = (gridId, cell) => ResolveContainerSlotCount(gridId, cell),
            };

            session.PlayerJoined += OnPlayerJoined;
            session.PlayerLeft += OnPlayerLeft;
            session.ChatReceived += OnChatReceived;
            session.DiagnosticLogged += OnDiagnosticLogged;
            syncServer.BlockChanged += OnBlockChanged;

            session.Start(port);
        }
        catch (Exception ex)
        {
            GD.PushError($"[server] Failed to bind UDP port {port}: {ex.Message}");
            syncServer?.Dispose();
            session?.Dispose();
            transport?.Dispose();
            return false;
        }

        _transport = transport;
        _session = session;
        _syncServer = syncServer;

        GD.Print(FormattableString.Invariant(
            $"[server] Dedicated server listening on UDP port {session.Port} (world '{_worldName}', max_players={maxPlayers}, itemset={itemset.Header.Name}, hash={itemsetHash})"));

        // Immediate save-and-quit when --quit-after-save is set without --seconds or --frames.
        if (_quitAfterSave && _maxSeconds is null && _maxFrames is null)
        {
            bool savedOk = SaveWorld();
            ShutdownServer();
            CallDeferred(nameof(QuitTreeDeferred), savedOk ? 0 : 1);
        }

        return true;
    }

    public override void _Process(double delta)
    {
        if (_shuttingDown || _session is null || _syncServer is null)
            return;

        double dt = Math.Clamp(double.IsFinite(delta) ? delta : 0.0, 0.0, ShipPhysics.MaxFrame);
        _session.Poll();
        _syncServer.Tick(dt);

        _frames++;
        _elapsedSeconds += dt;

        bool timeDone = _maxSeconds is { } s && _elapsedSeconds >= s;
        bool framesDone = _maxSeconds is null && _maxFrames is { } f && _frames >= f;
        if (timeDone || framesDone)
        {
            bool savedOk = !_shouldSaveOnExit || SaveWorld();
            GD.Print(FormattableString.Invariant(
                $"[server] Timed run complete ({_frames} frames, {_elapsedSeconds:0.###} s); shutting down"));
            ShutdownServer();
            GetTree().Quit(savedOk ? 0 : 1);
        }
    }

    /// <summary>Saves the world (when configured) and stops the server cleanly (used on window close / SIGTERM).</summary>
    public bool SaveAndShutdown()
    {
        if (_shuttingDown) return true;
        bool savedOk = !_shouldSaveOnExit || SaveWorld();
        ShutdownServer();
        return savedOk;
    }

    /// <summary>Exports the authoritative snapshot from <see cref="WorldSyncServer"/> and persists it via <see cref="WorldStore"/>.</summary>
    public bool SaveWorld()
    {
        if (_syncServer is null || string.IsNullOrWhiteSpace(_savePath))
            return true;

        try
        {
            WorldSnapshot snapshot = _syncServer.ExportSnapshot(DateTimeOffset.Now);
            WorldStore.SaveFile(_savePath, snapshot);
            GD.Print($"[server] Saved world '{_worldName}' to {_savePath}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or WorldSaveException)
        {
            GD.PushError($"[server] Failed to save world '{_worldName}' to {_savePath}: {ex.Message}");
            return false;
        }
    }

    public override void _ExitTree()
    {
        ShutdownServer();
        base._ExitTree();
    }

    void QuitTreeDeferred(int exitCode)
    {
        if (IsInsideTree())
            GetTree().Quit(exitCode);
    }

    void ShutdownServer()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;

        if (_syncServer is not null)
        {
            _syncServer.BlockChanged -= OnBlockChanged;
            _syncServer.Dispose();
            _syncServer = null;
        }

        if (_session is not null)
        {
            _session.PlayerJoined -= OnPlayerJoined;
            _session.PlayerLeft -= OnPlayerLeft;
            _session.ChatReceived -= OnChatReceived;
            _session.DiagnosticLogged -= OnDiagnosticLogged;
            _session.Stop("Server shutting down");
            _session.Dispose();
            _session = null;
        }

        if (_transport is not null)
        {
            _transport.Flush();
            _transport.Dispose();
            _transport = null;
        }
    }

    bool ValidateBlockPlace(BlockPlaceRequestMessage req) =>
        _itemset is not null && _itemset.ItemsByBlockId.ContainsKey(req.BlockId);

    int ResolveContainerSlotCount(int gridId, Int3 cell)
    {
        if (_syncServer is null || _itemset is null)
            return WorldSyncServer.DefaultContainerSlots;

        int blockId = _syncServer.GetBlockAt(gridId, cell);
        if (blockId != WorldSnapshot.AirBlockId &&
            _itemset.ItemsByBlockId.TryGetValue(blockId, out var item) &&
            item.Get<ContainerComponent>() is { } container)
        {
            return ContainerRules.SlotCount(container);
        }

        return WorldSyncServer.DefaultContainerSlots;
    }

    void OnPlayerJoined(ServerPlayer player) =>
        GD.Print($"[server] Player '{player.Name}' (#{player.PlayerId}) joined");

    void OnPlayerLeft(ServerPlayer player, string reason) =>
        GD.Print($"[server] Player '{player.Name}' (#{player.PlayerId}) disconnected ({reason})");

    void OnChatReceived(ChatMessagePacket msg) =>
        GD.Print($"[chat] {msg.SenderName}: {msg.Text}");

    void OnDiagnosticLogged(string diagnostic) =>
        GD.PushWarning($"[server] {diagnostic}");

    void OnBlockChanged(BlockDeltaMessage delta)
    {
        string action = delta.IsRemoval ? "removed" : FormattableString.Invariant($"placed blockId={delta.BlockId} orient={delta.Orientation}");
        GD.Print(FormattableString.Invariant(
            $"[server] Block delta grid={delta.GridId} cell=({delta.Cell.X},{delta.Cell.Y},{delta.Cell.Z}) {action} by player #{delta.ActorPlayerId}"));
    }

    static bool ResolveWorldAndItemset(
        ContentLibrary library,
        GameArgs args,
        out ItemsetDef itemset,
        out WorldSnapshot snapshot,
        out string? savePath,
        out string? error)
    {
        itemset = null!;
        snapshot = null!;
        savePath = null;
        error = null;

        if (args.Load is { } loadName)
        {
            string? path = WorldSaves.FindFile(loadName);
            if (path is null)
            {
                error = $"Saved world '{loadName}' was not found.";
                return false;
            }

            try
            {
                snapshot = WorldStore.Load(path);
            }
            catch (Exception ex) when (ex is WorldSaveException or IOException or UnauthorizedAccessException)
            {
                error = $"Could not load '{loadName}': {ex.Message}";
                return false;
            }

            ItemsetEntry? entry = args.Itemset is { } explicitChoice
                ? PickItemsetEntry(library, explicitChoice, out error)
                : MatchSavedItemset(library, snapshot, out error);
            if (entry is null)
                return false;

            if (!ParseItemset(entry, out itemset, out error))
                return false;

            savePath = path.EndsWith(".wrl", StringComparison.OrdinalIgnoreCase)
                ? Path.ChangeExtension(path, WorldStore.Extension)
                : path;
            return true;
        }

        string choice = args.Itemset ?? "auto";
        var selectedEntry = PickItemsetEntry(library, choice, out error);
        if (selectedEntry is null)
            return false;

        if (!ParseItemset(selectedEntry, out itemset, out error))
            return false;

        string worldName = args.NewWorld is { Length: > 0 } n ? n : WorldSaves.NextDefaultName();
        int seed = args.Seed ?? WorldSaves.DefaultSeed;
        var binding = new ItemsetBinding(
            selectedEntry.Header.Key,
            selectedEntry.Header.Name,
            selectedEntry.Pack.Id,
            itemset.Fingerprint);

        snapshot = GenerateHeadlessWorldSnapshot(worldName, binding, itemset, seed, args.Creative, args.TexturePacks);
        savePath = WorldSaves.PathFor(worldName);
        return true;
    }

    static ItemsetEntry? PickItemsetEntry(ContentLibrary library, string choice, out string? error)
    {
        error = null;
        if (choice == "auto")
        {
            var entry = library.Itemsets.FirstOrDefault(e => e.Pack == library.BaseInstall) ?? library.Itemsets.FirstOrDefault();
            if (entry is null) error = "No itemsets were found.";
            return entry;
        }

        return library.FindItemset(choice, out error);
    }

    static ItemsetEntry? MatchSavedItemset(ContentLibrary library, WorldSnapshot saved, out string? error)
    {
        error = null;
        var binding = saved.Itemset;
        var sameKey = library.Itemsets
            .Where(e => e.Header.Key.Equals(binding.Key, StringComparison.Ordinal))
            .OrderByDescending(e => e.Pack.Id.Equals(binding.PackId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var candidate in sameKey)
        {
            var diags = new DiagnosticBag();
            var parsed = ItemsetParser.Parse(candidate.Pack.Source, candidate.Path, diags);
            if (parsed is not null && parsed.Fingerprint.Equals(binding.Fingerprint, StringComparison.Ordinal))
                return candidate;
        }

        if (sameKey.Count > 0)
            return sameKey[0];

        error = $"Itemset '{binding.Name}' ({binding.Key}) from pack '{binding.PackId}' is not installed.";
        return null;
    }

    static bool ParseItemset(ItemsetEntry entry, out ItemsetDef itemset, out string? error)
    {
        var diagnostics = new DiagnosticBag();
        var parsed = ItemsetParser.Parse(entry.Pack.Source, entry.Path, diagnostics);
        foreach (var d in diagnostics.AtLeast(Severity.Warning))
            GD.PushWarning($"[server] Itemset {entry.Header.Name}: {d}");

        if (parsed is null)
        {
            itemset = null!;
            error = $"Could not parse itemset '{entry.Header.Name}': " +
                    string.Join("; ", diagnostics.AtLeast(Severity.Error).Take(3));
            return false;
        }

        itemset = parsed;
        error = null;
        return true;
    }

    /// <summary>
    /// Generates the standard 3-asteroid field directly into a <see cref="WorldSnapshot"/> without constructing GPU
    /// textures, chunk meshes, or scene nodes. Mirrors <see cref="AsteroidGenerator.Generate"/>.
    /// </summary>
    static WorldSnapshot GenerateHeadlessWorldSnapshot(
        string worldName,
        ItemsetBinding binding,
        ItemsetDef itemset,
        int seed,
        bool creative,
        IReadOnlyList<string> texturePackIds)
    {
        var paletteIds = new List<int> { WorldSnapshot.AirBlockId };
        var singleCellItems = new List<(ushort Index, ItemDef Item)>();

        foreach (var item in itemset.Blocks)
        {
            var block = item.Block!;
            if (!BlockShape.Build(block).IsSingleCell)
                continue;
            ushort idx = (ushort)paletteIds.Count;
            paletteIds.Add(block.BlockId);
            singleCellItems.Add((idx, item));
        }

        var cells = new ushort[VoxelWorld.Size * VoxelWorld.Size * VoxelWorld.Size];

        var anyRock = RockPaletteRules.PickRockPalette(
            singleCellItems.Where(e => e.Item.Get<AsteroidComponent>() is not null).Select(e => e.Index),
            singleCellItems.Select(e => e.Index),
            singleCellItems.Select(e => e.Index));

        using var noise = new FastNoiseLite
        {
            Seed = seed,
            NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex,
            Frequency = 0.07f,
        };
        using var rng = new RandomNumberGenerator { Seed = (ulong)seed };

        RockSpec[] rocks =
        [
            new(new Vector3(64, 64, 64), 22, AsteroidType.Light),
            new(new Vector3(26, 92, 40), 12, AsteroidType.Medium),
            new(new Vector3(100, 44, 96), 15, AsteroidType.Heavy),
        ];

        foreach (var rock in rocks)
        {
            var ofType = singleCellItems
                .Where(e => e.Item.Get<AsteroidComponent>()?.AsteroidType == rock.Type)
                .OrderBy(e => e.Item.ItemId)
                .Select(e => e.Index)
                .ToList();
            IReadOnlyList<ushort> rockPalette = ofType.Count > 0 ? ofType : anyRock;
            if (rockPalette.Count == 0) continue;

            var minerals = singleCellItems
                .Where(e => e.Item.Get<MineralComponent>()?.AsteroidType == rock.Type)
                .Select(e => (Block: e.Index, Weight: Math.Max(1, e.Item.Get<MineralComponent>()!.Rarity)))
                .ToList();
            int totalWeight = minerals.Sum(m => m.Weight);

            int reach = (int)(rock.Radius * 1.5f);
            for (int z = -reach; z <= reach; z++)
            for (int y = -reach; y <= reach; y++)
            for (int x = -reach; x <= reach; x++)
            {
                int wx = (int)(rock.Center.X + x);
                int wy = (int)(rock.Center.Y + y);
                int wz = (int)(rock.Center.Z + z);
                if (wx < 0 || wy < 0 || wz < 0 || wx >= VoxelWorld.Size || wy >= VoxelWorld.Size || wz >= VoxelWorld.Size)
                    continue;

                float density = rock.Radius - new Vector3(x, y, z).Length() + noise.GetNoise3D(wx, wy, wz) * rock.Radius * 0.45f;
                if (density <= 0f) continue;

                ushort block = rockPalette[0];
                float roll = rng.Randf();
                if (totalWeight > 0 && roll < 0.05f)
                {
                    int pick = rng.RandiRange(1, totalWeight);
                    foreach (var mineral in minerals)
                    {
                        if ((pick -= mineral.Weight) <= 0)
                        {
                            block = mineral.Block;
                            break;
                        }
                    }
                }
                else if (rockPalette.Count > 1 && roll < 0.13f)
                {
                    block = rockPalette[rng.RandiRange(1, rockPalette.Count - 1)];
                }

                cells[WorldSnapshot.CellIndex(VoxelWorld.Size, wx, wy, wz)] = block;
            }
        }

        var mainRock = rocks[0];
        var eye = mainRock.Center + new Vector3(0, mainRock.Radius * 0.3f, mainRock.Radius * 2.1f);
        var forward = (mainRock.Center - eye).Normalized();
        float yaw = MathF.Atan2(-forward.X, -forward.Z);
        float pitch = MathF.Asin(Math.Clamp(forward.Y, -1f, 1f));
        var spawnPlayer = new PlayerState(eye.ToNumerics(), Num.Vector3.Zero, pitch, yaw);

        return new WorldSnapshot(
            worldName,
            DateTimeOffset.Now,
            binding,
            seed,
            VoxelWorld.Size,
            paletteIds.ToArray(),
            cells,
            spawnPlayer,
            [])
        {
            Creative = creative,
            TexturePacks = [.. texturePackIds],
            Rules = GameSettings.Cvars.Export(CvarFlags.World),
            CheatsUsed = GameSettings.Cvars.CheatsUsed,
        };
    }
}
