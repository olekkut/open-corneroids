using Godot;
using OpenCorneroids.Content;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Content.Vfs;
using OpenCorneroids.Game.Audio;
using OpenCorneroids.Game.Content;
using OpenCorneroids.Game.Multiplayer;
using OpenCorneroids.Game.Persistence;
using OpenCorneroids.Game.Player;
using OpenCorneroids.Game.Settings;
using OpenCorneroids.Game.Ui;
using OpenCorneroids.Simulation.Audio;
using OpenCorneroids.Simulation.Debugging;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Multiplayer;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;
using OpenCorneroids.Simulation.Shapes;
using Orientation = OpenCorneroids.Simulation.Shapes.Orientation;

namespace OpenCorneroids.Game.World;

/// <summary>
/// One play session: space environment, asteroids (generated, or restored from a save), ships, the player camera, the
/// HUD and the in-world windows. It can turn itself back into a <see cref="WorldSnapshot"/>.
/// </summary>
public partial class WorldView : Node3D, IDebugConsoleHost
{
    public event Action? ExitRequested;

    /// <summary>Ours: raised when the player runs console <c>connect &lt;addr[:port]&gt;</c> in-world.</summary>
    public event Action<string, int>? ConnectRequested;

    /// <summary>Ours: active multiplayer host or client controller, or null in single-player.</summary>
    public MultiplayerWorldController? Network { get; private set; }

    /// <summary>Ours: true while connected as a remote multiplayer client (server owns saves and sv_ rules).</summary>
    public bool IsRemoteClient => Network?.IsRemoteClient == true;

    public ItemsetDef Itemset { get; private set; } = null!;
    public BlockTextures Textures { get; private set; } = null!;
    /// <summary>Null when the itemset's sprite atlas could not be resolved; non-block icons then fall back to badges.</summary>
    public SpriteTextures? Sprites { get; private set; }
    public ItemIcons Icons { get; private set; } = null!;
    public VoxelWorld Voxels { get; private set; } = null!;
    /// <summary>The static world and the ships.</summary>
    public GridSet Grids { get; private set; } = null!;
    public FlyCamera Player { get; private set; } = null!;
    /// <summary>The player's survival inventory. Exists in creative too, so callers never need a null check; creative
    /// leaves it alone, and it is saved and restored in either mode.</summary>
    public Inventory Inventory { get; private set; } = null!;
    /// <summary>The beacons the player put with the beacon tool (B), in world space; drawn by the markers and saved.</summary>
    public List<Simulation.Navigation.Beacon> Beacons { get; } = [];
    /// <summary>The survival suit; null until the world has had a survival player (a creative world never switched to
    /// survival). Kept, saved and restored while in creative.</summary>
    public Suit? Suit { get; private set; }
    public bool Creative => Info.Creative;
    /// <summary>Name, seed, rules and texture packs: what the save keeps besides the world itself.</summary>
    public WorldInfo Info { get; private set; } = null!;
    /// <summary>The itemset this world is played with now. Saves are bound to it, so a world loaded after a warning or
    /// a confirmation is bound to the new content from its next save on.</summary>
    public ItemsetBinding Binding { get; private set; } = null!;
    /// <summary>Solid cells (and objects) of the loaded save, world and ships, that became air because this palette
    /// lacks their block (or they lie outside this build's grid sizes).</summary>
    public int LostCells { get; private set; }
    /// <summary>Saved items (inventory and suit) that found no room on this load and are gone once the world is saved.</summary>
    public long LostItems { get; private set; }
    /// <summary>
    /// What this load could not restore exactly as saved, one sentence each, for the player: the inventory and suit,
    /// turned blocks that face the default way now, console bindings that no longer fit their blocks.
    /// </summary>
    public IReadOnlyList<string> LoadNotes => _loadNotes;
    readonly List<string> _loadNotes = [];
    /// <summary>
    /// While true, <see cref="Save"/> writes nothing: the player has not yet agreed that this load may lose content,
    /// so the file on disk, which still has it, must not be replaced by an F5, leaving or closing the window.
    /// </summary>
    public bool HoldSaves { get; set; }

    /// <summary>How multi-block faces lay out their texture regions (<c>--texture-mapping</c>). A display choice, not
    /// saved with the world. Set before <see cref="Setup"/>.</summary>
    public TextureMapping Mapping { get; init; } = TextureMapping.Stretch;

    Hud _hud = null!;
    GameWindows _windows = null!;
    Projectiles _shots = null!;
    ThrownTorches _torches = null!;
    HeldItem _held = null!;
    FloatingItems? _drops;
    IContentSource? _contentView;
    PlayMode? _networkBoundMode;
    bool _networkEventsBound;
    string _packId = "";
    Vector3 _eye;
    readonly ShipPhysics _shipPhysics = new();
    /// <summary>Cached door callbacks: stepped every frame at world level so doors keep moving while the player is dead.</summary>
    readonly Func<BlockGrid, Func<Vector3I, bool>, bool> _doorBlocked;
    readonly Action<WorldObject> _doorRefused;
    bool _doorCheckBody;
    Vector3 _doorEye;

    Godot.Environment? _environment;
    readonly TreeSubscriptionGate _cvarSubscription = new();
    bool _autoexecPending;
    CanvasLayer _menus = null!;
    bool _welcomePending;

    public WorldView()
    {
        _doorBlocked = (grid, cells) => _doorCheckBody && PlayerMotor.BodyOverlaps(grid, _doorEye, cells);
        _doorRefused = door => _hud.Flash($"{Grids.Palette.Item(door.Block).Name} can't close: you are in the way", warning: true);
    }

    /// <summary>Mineral parasites, swarm eggs, needles and scavengers.</summary>
    public CreatureSystem Creatures { get; private set; } = null!;

    /// <summary>In-game drop-down developer/debug console (<c>`</c>).</summary>
    public DebugConsoleOverlay DebugConsole { get; private set; } = null!;

    /// <summary>Ours: multiplayer Enter-activated chat feed and input bar (inactive in single-player).</summary>
    public ChatOverlay Chat { get; private set; } = null!;

    /// <summary>Ours: multiplayer Tab-held scoreboard overlay (inactive in single-player).</summary>
    public ScoreboardOverlay Scoreboard { get; private set; } = null!;

    public delegate Task ProgressReporter(string step, double fraction, string? detail = null, string? completed = null);

    static CvarStore Cvars => GameSettings.Cvars;

    /// <summary>Where pickups go: slot by slot from the hotbar as in the original, or topping up first (ours).</summary>
    static FillOrder FillOrderRule => InventorySize.FillOrderOf(Cvars.Bool(Simulation.Settings.Cvars.InventoryFillHotbarFirst));

    bool MenusOpen => _menus.GetChildren().Any(c => !c.IsQueuedForDeletion());

    /// <summary>Builds the world from a loaded itemset. Must be called once the view is in the scene tree.</summary>
    /// <param name="saved">The save to restore, or null to generate asteroids from <see cref="WorldInfo.Seed"/>.</param>
    public bool Setup(LoadedItemset loaded, WorldInfo info, WorldSnapshot? saved = null) =>
        SetupAsync(loaded, info, saved, null).GetAwaiter().GetResult();

    /// <summary>Builds the world asynchronously, optionally reporting step-by-step progress.</summary>
    public async Task<bool> SetupAsync(
        LoadedItemset loaded,
        WorldInfo info,
        WorldSnapshot? saved = null,
        ProgressReporter? onProgress = null,
        bool isRemoteClient = false)
    {
        // The F3 timers start again with this world (what loading costs is not a frame).
        PerfMonitor.Timers.Restart();
        if (onProgress != null) await onProgress("Compiling block textures & materials...", 0.40);
        var itemset = loaded.Itemset!;
        _contentView = loaded.View;
        var textures = BlockTextures.Create(loaded);
        var palette = BlockPalette.Build(itemset, textures);
        // Asteroids are built from grid blocks, so an itemset needs at least one single-cell block to make a world.
        if (!palette.GridIndices.Any()) return false;
        Itemset = itemset;
        Textures = textures;
        Sprites = SpriteTextures.Create(loaded);
        Icons = new ItemIcons(textures, Sprites);
        Info = info;
        var header = loaded.Entry.Header;
        Binding = new ItemsetBinding(header.Key, header.Name, loaded.Entry.Pack.Id, itemset.Fingerprint);
        bool creative = info.Creative;
        // This world's rules: the saved ones, or the original game's for a new world. Preferences stay as they are.
        foreach (var problem in Cvars.Import(saved?.Rules ?? new Dictionary<string, string>(), CvarFlags.World))
            GD.PushWarning($"World rules of '{info.Name}': {problem}");
        Cvars.CheatsUsed = saved?.CheatsUsed ?? false;
        // The inventory size is read once, here; a world saved before the rule existed keeps its larger inventory.
        int inventorySlots = InventorySize.Apply(Cvars, saved);

        if (onProgress != null) await onProgress("Initializing voxel environment...", 0.48, completed: "Textures & materials compiled");

        AddEnvironment();

        var world = new VoxelWorld { Name = "VoxelWorld" };
        world.Initialize(palette, textures, Mapping);
        AddChild(world);
        Voxels = world;
        Grids = new GridSet(world, this);
        Grids.ContentsSpilled += SpillContainer;
        Vector3 eye, target = default;
        if (saved is null)
        {
            if (onProgress != null) await onProgress("Generating asteroid field...", 0.55);
            (eye, target) = AsteroidGenerator.Generate(world, info.Seed);
            if (onProgress != null) await onProgress("Building asteroid meshes...", 0.70, completed: "Asteroids generated");
            world.RebuildAll();
        }
        else
        {
            eye = await RestoreSavedGridsAsync(world, saved, onProgress);
        }

        if (onProgress != null) await onProgress("Configuring HUD & player systems...", 0.88, completed: saved != null ? $"{saved.Ships.Count} ships imported" : "Asteroid meshes built");

        var hud = new Hud { Name = "Hud" };
        AddChild(hud);
        _packId = loaded.View.PackId;
        hud.Setup($"{info.Name}  -  {header.Name} by {header.Author}  [{_packId}]{(creative ? "  (creative)" : "")}", Icons);
        _hud = hud;
        var markers = new SpaceMarkers { Name = "Markers" };
        hud.AddChild(markers);
        hud.MoveChild(markers, 0);   // under the rest of the HUD
        markers.Setup(Grids, Beacons);

        Inventory = Inventory.ForItemset(itemset, inventorySlots);
        // The order the item check before loading used (the same as the rule just imported), so they agree.
        Inventory.Order = InventorySize.FillOrderFor(saved);
        // The survival inventory and suit come back whatever the mode: a survival world saved while in creative keeps
        // them, and switching back to survival finds them.
        if (saved is not null) RestorePlayerItems(saved);
        PlayMode mode;
        var windows = new GameWindows { Name = "Windows", ShouldCaptureOnClose = ShouldCaptureMouse };
        AddChild(windows);
        _windows = windows;
        if (creative)
        {
            mode = new CreativeMode(Grids, hud);
            windows.Setup(null, null, itemset, Icons, []);
        }
        else
        {
            if (saved is null || (isRemoteClient && saved.Inventory.All(s => s is null)))
            {
                int leftOver = StartingKit.Give(Inventory, itemset, Crafting.MainInventory);
                if (leftOver > 0) GD.PushWarning($"Starting kit: {leftOver} items did not fit the inventory");
            }
            // A save from before suits existed starts a fresh one.
            Suit ??= new Suit(itemset);
            mode = new SurvivalMode(Grids, hud, Inventory, itemset, Suit);
            windows.Setup(Inventory, Suit, itemset, Icons, StartingKit.Endless(itemset));
        }
        hud.SetControls(mode.Controls + "   F5 save");

        var consoleOverlay = new DebugConsoleOverlay { Name = "DebugConsole" };
        AddChild(consoleOverlay);
        consoleOverlay.Setup(this, ShouldCaptureMouse);
        DebugConsole = consoleOverlay;

        var chatOverlay = new ChatOverlay { Name = "Chat" };
        AddChild(chatOverlay);
        chatOverlay.Setup(ShouldCaptureMouse);
        Chat = chatOverlay;

        var scoreboardOverlay = new ScoreboardOverlay { Name = "Scoreboard" };
        AddChild(scoreboardOverlay);
        scoreboardOverlay.Setup(CanShowScoreboard);
        Scoreboard = scoreboardOverlay;

        var camera = new FlyCamera { Name = "Player", Position = eye, Beacons = Beacons };
        AddChild(camera);
        if (saved is null)
        {
            // From the position, which works before the world is in the scene (loading builds it off-screen).
            camera.LookAtFromPosition(eye, target, Vector3.Up);
        }
        else
        {
            camera.Rotation = new Vector3(saved.Player.Pitch, saved.Player.Yaw, saved.Player.Roll);
            camera.Motor.Velocity = saved.Player.Velocity.ToGodot();
        }
        var shots = new Projectiles { Name = "Projectiles" };
        AddChild(shots);
        shots.Setup(Grids, itemset);
        shots.Player = camera;
        var creatures = new CreatureSystem { Name = "Creatures" };
        AddChild(creatures);
        creatures.Setup(Grids, loaded.View, camera, shots);
        Creatures = creatures;
        shots.BlockDestroyed += name => hud.Log($"Shot apart: {name}");
        mode.Shots = shots;
        _shots = shots;
        var torches = new ThrownTorches { Name = "ThrownTorches" };
        AddChild(torches);
        torches.Setup(Grids, Icons);
        mode.Torchlight = torches;
        _torches = torches;
        if (mode is SurvivalMode survival)
            survival.Drops = EnsureDrops();
        camera.Setup(Grids, hud, mode, windows, consoleOverlay, chatOverlay);
        // The Game menu, Options and the welcome window sit above the HUD and the in-world windows.
        _menus = new CanvasLayer { Name = "Menus", Layer = 6 };
        AddChild(_menus);
        camera.MenusOpen = () => MenusOpen;
        camera.MenuRequested += OpenGameMenu;
        camera.HelpRequested += ShowWelcome;
        _welcomePending = !isRemoteClient && Cvars.Bool(Simulation.Settings.Cvars.Welcome);
        camera.SaveRequested += () => Save();
        camera.MakeCurrent();
        camera.AddChild(SpaceDust.Create());
        var held = new HeldItem { Name = "HeldItem" };
        camera.AddChild(held);
        held.Setup(mode, Icons);
        _held = held;
        Player = camera;
        _eye = eye;
        camera.Fov = Cvars.Float(Simulation.Settings.Cvars.Fov);

        // The player's own commands for every world (e.g. their favourite rules), on the first frame in the scene.
        _autoexecPending = GameSettings.TryReadConfig(GameSettings.AutoexecFile, out _, out _);

        if (onProgress != null) await onProgress("Ready to launch!", 1.0, completed: "Player & HUD ready");
        return true;
    }

    void OnSettingChanged(Cvar cvar, double value)
    {
        if (cvar == Simulation.Settings.Cvars.Fov && Player is not null && IsInstanceValid(Player)) Player.Fov = (float)value;
        if (cvar == Simulation.Settings.Cvars.InventoryFillHotbarFirst && Inventory is not null) Inventory.Order = FillOrderRule;
        if (cvar == Simulation.Settings.Cvars.BatchObjects) BlockGrid.BatchingChanged();
        if (IsInsideTree()) Settings.Visuals.Changed(GetTree(), cvar, _environment);
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        _cvarSubscription.OnEnterTree(() => Cvars.Changed += OnSettingChanged);
        if (Player is not null && IsInstanceValid(Player))
            Player.Fov = Cvars.Float(Simulation.Settings.Cvars.Fov);
        if (Inventory is not null)
            Inventory.Order = FillOrderRule;
    }

    public override void _ExitTree()
    {
        // The store outlives this world; leaving the handler would keep the whole view alive.
        _cvarSubscription.OnExitTree(() => Cvars.Changed -= OnSettingChanged);
        Chat?.Bind(null);
        Scoreboard?.Bind(null);
        UnbindMultiplayerEvents();
        Network?.Shutdown("World closed");
        SoundSystem.Current?.StopWorldSounds();
        Voxels?.Parts.Clear();
        base._ExitTree();
    }

    /// <summary>Ours: starts hosting this world as an ENet listen server on <paramref name="port"/>.</summary>
    public bool StartMultiplayerHost(int port, out string? error)
    {
        EnsureMultiplayerController();
        BindMultiplayerEvents();
        if (!Network!.StartHost(this, _contentView, port, out error))
        {
            UnbindMultiplayerEvents();
            return false;
        }
        Chat?.Bind(Network);
        Scoreboard?.Bind(Network);
        return true;
    }

    /// <summary>Ours: attaches an already-connected multiplayer client session to this world.</summary>
    public void AttachMultiplayerClient(
        ENetClientTransport transport,
        ClientSession session,
        WorldSyncClient syncClient,
        string remoteEndpoint)
    {
        EnsureMultiplayerController();
        BindMultiplayerEvents();
        if (Creatures is not null && IsInstanceValid(Creatures))
            Creatures.ProcessMode = ProcessModeEnum.Disabled;
        Network!.AttachClient(this, _contentView, transport, session, syncClient, remoteEndpoint);
        Chat?.Bind(Network);
        Scoreboard?.Bind(Network);
    }

    /// <summary>Ours: spawns a floating item received from a multiplayer server.</summary>
    public void SpawnNetworkFloatingItem(int itemId, int quantity, Vector3 position, Vector3 velocity)
    {
        if (Creative || quantity <= 0) return;
        EnsureDrops().Drop(itemId, quantity, position, velocity, pickupDelay: 0.0);
    }

    /// <summary>Ours: spawns a projectile visual received from a multiplayer server.</summary>
    public void SpawnNetworkProjectile(int projectileDefId, Vector3 origin, Vector3 velocity)
    {
        if (_shots is null || !Itemset.Projectiles.TryGetValue(projectileDefId, out var def))
            return;
        if (velocity.LengthSquared() < 1e-6f)
            return;
        float speedScale = def.Speed > 1e-3f ? velocity.Length() / def.Speed : 1f;
        _shots.Fire(def, origin, velocity.Normalized(), Vector3.Zero, fromPlayer: false, speedScale: speedScale);
    }

    void EnsureMultiplayerController()
    {
        if (Network is not null && IsInstanceValid(Network)) return;
        Network = new MultiplayerWorldController { Name = "Network" };
        AddChild(Network);
    }

    void BindMultiplayerEvents()
    {
        if (Network is null) return;
        if (!_networkEventsBound)
        {
            Grids.BlockBroken += OnNetworkBlockBroken;
            Player.ContainerOpened += OnNetworkContainerOpened;
            Player.ConsoleSeatChanged += OnNetworkConsoleSeatChanged;
            _windows.ContainerClosed += OnNetworkContainerClosed;
            _networkEventsBound = true;
        }
        RebindPlayModeNetworkEvents(Player.Mode);
    }

    void UnbindMultiplayerEvents()
    {
        if (_networkEventsBound)
        {
            if (Grids is not null) Grids.BlockBroken -= OnNetworkBlockBroken;
            if (Player is not null && IsInstanceValid(Player))
            {
                Player.ContainerOpened -= OnNetworkContainerOpened;
                Player.ConsoleSeatChanged -= OnNetworkConsoleSeatChanged;
            }
            if (_windows is not null && IsInstanceValid(_windows))
                _windows.ContainerClosed -= OnNetworkContainerClosed;
            _networkEventsBound = false;
        }
        RebindPlayModeNetworkEvents(null);
    }

    void RebindPlayModeNetworkEvents(PlayMode? nextMode)
    {
        if (_networkBoundMode is not null)
            _networkBoundMode.BlockPlaced -= OnNetworkBlockPlaced;
        _networkBoundMode = nextMode;
        if (_networkBoundMode is not null)
            _networkBoundMode.BlockPlaced += OnNetworkBlockPlaced;
    }

    void OnNetworkBlockPlaced(BlockGrid grid, Vector3I cell, ushort block, Orientation orientation) =>
        Network?.NotifyLocalBlockPlaced(grid, cell, block, orientation);

    void OnNetworkBlockBroken(BlockTarget target) =>
        Network?.NotifyLocalBlockBroken(target);

    void OnNetworkContainerOpened(BlockGrid grid, Int3 cell, Inventory container) =>
        Network?.NotifyLocalContainerOpened(grid, cell, container);

    void OnNetworkContainerClosed() =>
        Network?.NotifyLocalContainerClosed();

    void OnNetworkConsoleSeatChanged(BlockGrid grid, Int3 cell, bool sit) =>
        Network?.NotifyLocalConsoleSeat(grid, cell, sit);

    /// <summary>Runs <c>autoexec.cfg</c> now if it has not run yet in this world, so commands given later (such as
    /// <c>--console</c>) come after it, as in Source.</summary>
    public void RunAutoexec()
    {
        if (!_autoexecPending) return;
        _autoexecPending = false;
        DebugConsole.RunCommand($"exec {GameSettings.AutoexecFile}");
    }

    /// <summary>Esc: the "Game menu" (Options, Save and exit, Back to game), as in the original.</summary>
    void OpenGameMenu()
    {
        if (MenusOpen) return;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        InGameMenus.Pause(_menus, () => ExitRequested?.Invoke()).Closed += Recapture;
    }

    /// <summary>The welcome window, as the original shows on every load and on F1.</summary>
    public void ShowWelcome()
    {
        if (MenusOpen) return;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        InGameMenus.Welcome(_menus, Itemset, Icons, () =>
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
            _windows.OpenHelpWindow();
        }).Closed += Recapture;
    }

    bool ShouldCaptureMouse() =>
        Player is not null && IsInstanceValid(Player) &&
        MouseCapturePolicy.ShouldCaptureMouse(
            windowsOpen: _windows.IsOpen,
            menusOpen: MenusOpen,
            consoleOpen: DebugConsole.IsOpen,
            beaconDialogOpen: Player.BeaconDialogOpen,
            isDead: Player.IsDead,
            inputLocked: Player.InputLocked,
            chatOpen: Chat?.IsInputOpen == true);

    bool CanShowScoreboard() =>
        Network is { IsMultiplayer: true } &&
        Player is not null && IsInstanceValid(Player) &&
        !DebugConsole.IsOpen &&
        Chat?.IsInputOpen != true &&
        !_windows.IsOpen &&
        !MenusOpen &&
        !Player.BeaconDialogOpen &&
        !Player.InputLocked;

    /// <summary>Takes the mouse back for looking once the last menu closed (and no window or dialog wants it).</summary>
    void Recapture() => Callable.From(() =>
    {
        if (!IsInstanceValid(this) || !ShouldCaptureMouse()) return;
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }).CallDeferred();

    /// <summary>
    /// Ships move before the player does each frame (this node is processed before its children), so the camera
    /// follows a piloted ship where it is now and a standing player is pushed out of a ship that just moved into them.
    /// </summary>
    public override void _Process(double delta)
    {
        if (Player is null) return;
        // This node is processed first each frame, so here one frame of the section timers ends and the next begins.
        if (PerfMonitor.Timers.EndFrame() && _hud.DebugVisible) _hud.SetPerf(PerfMonitor.Readout());
        RunAutoexec();
        if (_chestLeftovers.Count > 0) ReleaseChestLeftovers();
        if (_welcomePending)
        {
            _welcomePending = false;
            if (!Player.InputLocked) ShowWelcome();
        }
        if (!IsRemoteClient)
        {
            using (PerfMonitor.Measure(PerfMonitor.Ships))
                _shipPhysics.Advance(delta, Grids, Player.PilotShip, Player.PilotControls((float)delta));
        }
        SoundSystem.Current?.SyncThrusters(Grids.Ships, Player.GlobalPosition);
        DoorTickRules.StepWorldDoors((float)delta, Player.IsDead, Player.PilotShip is not null, StepAllDoors);
    }

    void StepAllDoors(float dt, bool checkBody)
    {
        _doorCheckBody = checkBody;
        if (checkBody) _doorEye = Player.GlobalPosition;
        Grids.World.StepDoors(dt, _doorBlocked, _doorRefused);
        var ships = Grids.Ships;
        for (int i = 0; i < ships.Count; i++) ships[i].StepDoors(dt, _doorBlocked, _doorRefused);
    }

    public void Flash(string text, bool warning = false, double seconds = 2) => _hud.Flash(text, warning, seconds);

    public void SetCreative(bool creative)
    {
        Info = Info with { Creative = creative };
        var header = Itemset.Header;
        _hud.SetTitle($"{Info.Name}  -  {header.Name} by {header.Author}  [{_packId}]{(creative ? "  (creative)" : "")}");

        PlayMode mode;
        if (creative)
        {
            if (_windows.IsOpen) _windows.Close();
            mode = new CreativeMode(Grids, _hud) { Shots = _shots, Torchlight = _torches };
            _hud.HideSuit();
        }
        else
        {
            if (Suit is null)
            {
                if (Inventory.Slots.All(s => s is null))
                    StartingKit.Give(Inventory, Itemset, Crafting.MainInventory);
                Suit = new Suit(Itemset);
            }
            _windows.EnsureSurvival(Inventory, Suit, Itemset, Icons, StartingKit.Endless(Itemset));
            mode = new SurvivalMode(Grids, _hud, Inventory, Itemset, Suit) { Shots = _shots, Torchlight = _torches, Drops = EnsureDrops() };
        }
        _hud.SetControls(mode.Controls + "   F5 save");
        Player.SetMode(mode);
        _held.SetMode(mode);
        if (_networkEventsBound) RebindPlayModeNetworkEvents(mode);
    }

    /// <summary>
    /// The floating items, made the first time something has to float: at the start of a survival world, on a switch to
    /// survival, or when a chest breaks or gives back stacks in a world loaded in creative mode. Pickups go into the
    /// survival inventory, which every world keeps.
    /// </summary>
    FloatingItems EnsureDrops()
    {
        if (_drops is not null) return _drops;
        var drops = new FloatingItems { Name = "Drops" };
        AddChild(drops);
        drops.Setup(Inventory, Itemset, Icons, () => Player.GlobalPosition, () => Player.IsDead);
        drops.PickedUp += (name, count) =>
        {
            _hud.Flash($"+{count} {name}");
            SoundSystem.Current?.PlayLocal(SoundCue.ItemPickup);
        };
        _drops = drops;
        _windows.Toss = TossFromView;
        return drops;
    }

    /// <summary>
    /// Throws a stack out of an item window: from the eye along the view at <paramref name="speed"/>, out of reach of
    /// pickup for <c>sv_item_toss_pickup_delay</c> seconds, as in the original.
    /// </summary>
    void TossFromView(ItemStack stack, float speed)
    {
        if (_drops is null) return;   // not reached: the windows get this only once floating items exist
        var forward = -Player.GlobalTransform.Basis.Z;
        _drops.Drop(stack.ItemId, stack.Quantity, Player.GlobalPosition, forward * speed,
            Cvars.Get(Simulation.Settings.Cvars.ItemTossPickupDelay));
    }

    void AddEnvironment()
    {
        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.01f, 0.01f, 0.02f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.55f, 0.6f, 0.75f),
            AmbientLightEnergy = 0.35f,
            GlowEnabled = true,
            GlowIntensity = 0.6f,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
        };
        Settings.Visuals.Apply(environment);
        _environment = environment;
        AddChild(new WorldEnvironment { Environment = environment });
        AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, -40, 0), LightEnergy = 1.1f, LightColor = new Color(1f, 0.96f, 0.9f) });
        AddChild(Stars(900, seed: 7));
    }

    static MultiMeshInstance3D Stars(int count, int seed)
    {
        var rng = new RandomNumberGenerator { Seed = (ulong)seed };
        var multimesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new SphereMesh { Radius = 0.6f, Height = 1.2f, RadialSegments = 4, Rings = 2 },
            InstanceCount = count,
        };
        for (int i = 0; i < count; i++)
        {
            var direction = new Vector3(rng.Randfn(), rng.Randfn(), rng.Randfn()).Normalized();
            var scale = rng.RandfRange(0.4f, 1.6f);
            multimesh.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.One * scale), new Vector3(64, 64, 64) + direction * 600f));
        }
        return new MultiMeshInstance3D
        {
            Name = "Stars",
            Multimesh = multimesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.9f, 0.92f, 1f) },
        };
    }
}
