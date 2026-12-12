using Godot;
using OpenCorneroids.Content;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Game.Audio;
using OpenCorneroids.Game.Content;
using OpenCorneroids.Game.Persistence;
using OpenCorneroids.Game.Player;
using OpenCorneroids.Game.Settings;
using OpenCorneroids.Game.Ui;
using OpenCorneroids.Simulation.Audio;
using OpenCorneroids.Simulation.Debugging;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Shapes;
using OpenCorneroids.Simulation.Ships;
using Num = System.Numerics;
using Orientation = OpenCorneroids.Simulation.Shapes.Orientation;

namespace OpenCorneroids.Game.World;

/// <summary>
/// One play session: space environment, asteroids (generated, or restored from a save), ships, the player camera, the
/// HUD and the in-world windows. It can turn itself back into a <see cref="WorldSnapshot"/>.
/// </summary>
public partial class WorldView : Node3D, IDebugConsoleHost
{
    public event Action? ExitRequested;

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
    string _packId = "";
    Vector3 _eye;
    readonly ShipPhysics _shipPhysics = new();
    /// <summary>Cached door callbacks: stepped every frame at world level so doors keep moving while the player is dead.</summary>
    readonly Func<BlockGrid, Func<Vector3I, bool>, bool> _doorBlocked;
    readonly Action<WorldObject> _doorRefused;
    bool _doorCheckBody;
    Vector3 _doorEye;

    public WorldView()
    {
        _doorBlocked = (grid, cells) => _doorCheckBody && PlayerMotor.BodyOverlaps(grid, _doorEye, cells);
        _doorRefused = door => _hud.Flash($"{Grids.Palette.Item(door.Block).Name} can't close: you are in the way", warning: true);
    }
    /// <summary>Where <see cref="DemoShip"/> put its console, for <c>--launch</c>.</summary>
    Vector3I? _demoConsole;

    /// <summary>Mineral parasites, swarm eggs, needles and scavengers.</summary>
    public CreatureSystem Creatures { get; private set; } = null!;

    /// <summary>In-game drop-down developer/debug console (<c>`</c>).</summary>
    public DebugConsoleOverlay DebugConsole { get; private set; } = null!;

    public delegate Task ProgressReporter(string step, double fraction, string? detail = null, string? completed = null);

    /// <summary>Builds the world from a loaded itemset. Must be called once the view is in the scene tree.</summary>
    /// <param name="saved">The save to restore, or null to generate asteroids from <see cref="WorldInfo.Seed"/>.</param>
    public bool Setup(LoadedItemset loaded, WorldInfo info, WorldSnapshot? saved = null) =>
        SetupAsync(loaded, info, saved, null).GetAwaiter().GetResult();

    /// <summary>Builds the world asynchronously, optionally reporting step-by-step progress.</summary>
    public async Task<bool> SetupAsync(LoadedItemset loaded, WorldInfo info, WorldSnapshot? saved = null, ProgressReporter? onProgress = null)
    {
        // The F3 timers start again with this world (what loading costs is not a frame).
        PerfMonitor.Timers.Restart();
        if (onProgress != null) await onProgress("Compiling block textures & materials...", 0.40);
        var itemset = loaded.Itemset!;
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
            if (onProgress != null) await onProgress("Importing voxel world...", 0.50);
            // Objects whose block is gone, or that no longer fit this world, are dropped and counted like lost cells.
            LostCells = world.Import(saved.Palette, saved.Cells, saved.Size) + world.ImportObjects(saved.Objects);
            int unturned = world.ImportTurned(saved.Turned);
            int unbound = world.ImportConsoles(saved.Consoles);
            int unchested = KeepChestLeftovers(world, world.ImportContainers(saved.Containers));
            world.FlushMeshes();

            if (onProgress != null) await onProgress("Importing ships...", 0.60, completed: "World voxels rebuilt");

            int shipCount = saved.Ships.Count;
            for (int i = 0; i < shipCount; i++)
            {
                var savedShip = saved.Ships[i];
                if (onProgress != null && (shipCount <= 10 || (i + 1) % 5 == 0 || i == shipCount - 1))
                {
                    double frac = 0.60 + 0.25 * ((double)(i + 1) / shipCount);
                    string kind = savedShip.IsAsteroid ? "asteroid" : "ship";
                    await onProgress($"Loading {kind}s ({i + 1} of {shipCount})...", frac, detail: $"Size {savedShip.Size}³ {kind}");
                }
                var ship = savedShip.IsAsteroid
                    ? Grids.AddAsteroid(ShipGrid.SizeFor(savedShip.Size))
                    : Grids.AddShip(ShipGrid.SizeFor(savedShip.Size));
                ship.RestoreMotion(savedShip);
                if (!savedShip.IsAsteroid && !string.IsNullOrEmpty(savedShip.Name))
                    ship.Name = savedShip.Name;

                LostCells += ship.Import(savedShip.Palette, savedShip.Cells, savedShip.Size) + ship.ImportObjects(savedShip.Objects);
                unturned += ship.ImportTurned(savedShip.Turned);
                unbound += ship.ImportConsoles(savedShip.Consoles);
                unchested += KeepChestLeftovers(ship, ship.ImportContainers(savedShip.Containers));
                ship.FlushMeshes();
                // Everything it had is gone (counted above): an empty ship is not kept.
                if (ship.IsEmpty) Grids.RemoveShip(ship);
                else GD.Print(FormattableString.Invariant(
                    $"Loaded {ship.Name}: {ship.BlockCount} blocks, moving at {ship.LinearVelocity.Length():0.##} m/s, turning at {ship.AngularVelocity.Length():0.###} rad/s"));
            }
            eye = ToGodot(saved.Player.Position);
            if (unturned > 0)
                AddLoadNote($"{unturned} turned block(s) could not be turned again and face the default way.");
            if (unbound > 0)
                AddLoadNote($"{unbound} console binding(s) no longer matched their blocks and were dropped.");
            int beaconsDropped = Simulation.Navigation.Beacons.Restore(saved.Beacons, Beacons, Cvars.Int(Simulation.Settings.Cvars.BeaconNameMax));
            if (beaconsDropped > 0)
                AddLoadNote($"{beaconsDropped} beacon(s) had no name or no valid position and were dropped.");
            if (unchested > 0 || _chestLeftovers.Count > 0)
                AddLoadNote(FormattableString.Invariant($"{unchested} chest(s) no longer matched their blocks; {_chestLeftovers.Count} stack(s) that no longer fit a chest go into the inventory, and what does not fit there floats where the chest was for {Cvars.Get(Simulation.Settings.Cvars.ItemLifetime):0.#} s."));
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
            if (saved is null)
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
            camera.Motor.Velocity = ToGodot(saved.Player.Velocity);
            camera.Motor.Drift = ToGodot(saved.Player.Drift);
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
        {
            var drops = new FloatingItems { Name = "Drops" };
            AddChild(drops);
            drops.Setup(Inventory, itemset, Icons, () => camera.GlobalPosition, () => camera.IsDead);
            drops.PickedUp += (name, count) =>
            {
                hud.Flash($"+{count} {name}");
                SoundSystem.Current?.PlayLocal(SoundCue.ItemPickup);
            };
            survival.Drops = drops;
            _drops = drops;
            windows.Toss = TossFromView;
        }
        camera.Setup(Grids, hud, mode, windows, consoleOverlay);
        // The Game menu, Options and the welcome window sit above the HUD and the in-world windows.
        _menus = new CanvasLayer { Name = "Menus", Layer = 6 };
        AddChild(_menus);
        camera.MenusOpen = () => MenusOpen;
        camera.MenuRequested += OpenGameMenu;
        camera.HelpRequested += ShowWelcome;
        _welcomePending = Cvars.Bool(Simulation.Settings.Cvars.Welcome);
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

    static CvarStore Cvars => GameSettings.Cvars;

    Godot.Environment? _environment;

    /// <summary>Where pickups go: slot by slot from the hotbar as in the original, or topping up first (ours).</summary>
    static FillOrder FillOrderRule => InventorySize.FillOrderOf(Cvars.Bool(Simulation.Settings.Cvars.InventoryFillHotbarFirst));

    readonly TreeSubscriptionGate _cvarSubscription = new();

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
        SoundSystem.Current?.StopWorldSounds();
        Voxels?.Parts.Clear();
        base._ExitTree();
    }

    /// <summary>
    /// Ships move before the player does each frame (this node is processed before its children), so the camera
    /// follows a piloted ship where it is now and a standing player is pushed out of a ship that just moved into them.
    /// </summary>
    bool _autoexecPending;

    /// <summary>Runs <c>autoexec.cfg</c> now if it has not run yet in this world, so commands given later (such as
    /// <c>--console</c>) come after it, as in Source.</summary>
    public void RunAutoexec()
    {
        if (!_autoexecPending) return;
        _autoexecPending = false;
        DebugConsole.RunCommand($"exec {GameSettings.AutoexecFile}");
    }

    CanvasLayer _menus = null!;
    bool _welcomePending;

    bool MenusOpen => _menus.GetChildren().Any(c => !c.IsQueuedForDeletion());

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
            inputLocked: Player.InputLocked);

    /// <summary>Takes the mouse back for looking once the last menu closed (and no window or dialog wants it).</summary>
    void Recapture() => Callable.From(() =>
    {
        if (!IsInstanceValid(this) || !ShouldCaptureMouse()) return;
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }).CallDeferred();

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
        using (PerfMonitor.Measure(PerfMonitor.Ships))
            _shipPhysics.Advance(delta, Grids, Player.PilotShip, Player.PilotControls((float)delta));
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

    /// <summary>
    /// Puts the saved inventory and suit back (see <see cref="InventoryRestore"/>), in either mode. The suit is only
    /// created when the save has one, so a creative world that never had a survival player still has none.
    /// </summary>
    void RestorePlayerItems(WorldSnapshot saved)
    {
        var name = Itemset.Header.Name;
        var inventory = InventoryRestore.Restore(Inventory, saved.Inventory, Itemset);
        LostItems = inventory.LostItems;
        if (inventory.Describe(name) is { } inventoryNote) AddLoadNote(inventoryNote);
        if (saved.Suit is not { } suitState) return;
        Suit = new Suit(Itemset);
        var suit = InventoryRestore.RestoreSuit(Suit, suitState, Inventory);
        LostItems += suit.LostItems;
        if (suit.Describe(name) is { } suitNote) AddLoadNote(suitNote + ".");
    }

    void AddLoadNote(string note)
    {
        _loadNotes.Add(note);
        GD.PushWarning(note);
    }

    /// <summary>The world as it is right now, ready for <see cref="WorldStore.Save"/>.</summary>
    public WorldSnapshot ToSnapshot()
    {
        var (palette, cells) = Voxels.Export();
        var (eye, velocity) = Player.StandingSpot();
        var rotation = Player.Rotation;
        if (Player.PilotShip is { } piloted)
        {
            var toShip = piloted.ToGlobal(piloted.Mass.CenterOfMass.ToGodot()) - eye;
            rotation = FlyCamera.LevelRotation(toShip.LengthSquared() > 0.01f ? toShip : -Player.GlobalTransform.Basis.Z);
        }
        var player = new PlayerState(ToNumerics(eye), ToNumerics(velocity), rotation.X, rotation.Y) { Roll = rotation.Z };
        // Whatever the mode: a survival world saved while in creative must not lose its survival items. A stack held on
        // the cursor (saving with an item window open, or quitting from one) is saved with them.
        var slots = InventoryRestore.SlotsToSave(Inventory, Suit, _windows?.Hand.Held);
        return new WorldSnapshot(Info.Name, DateTimeOffset.Now, Binding, Info.Seed, VoxelWorld.Size, palette, cells, player, slots)
        {
            Creative = Creative,
            TexturePacks = Info.TexturePackIds,
            Objects = Voxels.ExportObjects(),
            Turned = Voxels.ExportTurned(),
            Consoles = Voxels.ExportConsoles(),
            Containers = Voxels.ExportContainers(),
            Beacons = [.. Beacons],
            Ships = [.. Grids.Ships.Where(s => !s.IsEmpty).Select(s => s.ToSnapshot())],
            Suit = Suit?.Save(),
            Rules = InventorySize.RulesToSave(Cvars.Export(CvarFlags.World), Cvars.Int(Simulation.Settings.Cvars.InventorySlots), slots.Count),
            CheatsUsed = Cvars.CheatsUsed,
        };
    }

    public string? Save()
    {
        if (HoldSaves)
        {
            GD.Print($"Not saving '{Info.Name}': the load has not been confirmed yet, so the file keeps what it had");
            return null;
        }
        try
        {
            WorldStore.SaveFile(Info.FilePath, ToSnapshot());
            GD.Print($"Saved world '{Info.Name}' to {Info.FilePath}");
            _hud.Flash("Saved");
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            var error = $"Could not save '{Info.Name}': {e.Message}";
            GD.PushError(error);
            _hud.Flash(error, warning: true, seconds: 6);
            return error;
        }
    }

    public void Flash(string text, bool warning = false, double seconds = 2) => _hud.Flash(text, warning, seconds);

    static Vector3 ToGodot(Num.Vector3 v) => new(v.X, v.Y, v.Z);
    static Num.Vector3 ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);

    public void Give(IEnumerable<(int ItemId, int Count)> items)
    {
        foreach (var (itemId, count) in items)
        {
            if (!Itemset.ItemsById.ContainsKey(itemId))
            {
                GD.PushWarning($"--give: item {itemId} is not in {Itemset.Header.Name}");
                continue;
            }
            int leftOver = Inventory.Add(itemId, count);
            if (leftOver > 0) GD.PushWarning($"--give: {leftOver} of item {itemId} did not fit");
        }
    }

    /// <summary>Opens a window right after loading (<c>--open</c>), for screenshots: "inventory", "crafting", "container", "console", or "power".</summary>
    public void OpenWindow(string which)
    {
        switch (which)
        {
            case "container":
                OpenAnyContainer();
                break;
            case "inventory":
                Player.OpenInventory();
                break;
            case "crafting":
                var table = Itemset.Items.FirstOrDefault(i => i.Get<CraftingStationComponent>()?.Station == CraftingStation.CraftingTable);
                Player.OpenCrafting(CraftingStation.CraftingTable, table?.Name ?? "Crafting table");
                break;
            case "console":
                foreach (var grid in Grids.Ships.Cast<BlockGrid>().Append(Voxels))
                {
                    foreach (var (cell, block) in grid.Blocks())
                        if (grid.Palette.Item(block).Get<ConsoleComponent>() is { } comp)
                        {
                            Player.OpenConsoleWindow(grid, cell, comp);
                            return;
                        }
                    foreach (var obj in grid.Objects)
                        if (grid.Palette.Item(obj.Block).Get<ConsoleComponent>() is { } comp)
                        {
                            Player.OpenConsoleWindow(grid, obj.Origin.ToGodot(), comp);
                            return;
                        }
                }
                GD.PushWarning("--open=console: no console block in the world or ships (try --demo-ship)");
                break;
            case "power":
                foreach (var grid in Grids.Ships.Cast<BlockGrid>().Append(Voxels))
                {
                    foreach (var (cell, block) in grid.PoweredBlocks())
                        if (grid.Systems.NetworkOf(new BlockTarget(grid, cell, null)) is { } net)
                        {
                            Player.OpenPowerWindow(net);
                            return;
                        }
                    foreach (var obj in grid.Objects)
                        if (grid.Palette.IsPowered(obj.Block) && grid.Systems.NetworkOf(new BlockTarget(grid, obj.Origin.ToGodot(), obj)) is { } net)
                        {
                            Player.OpenPowerWindow(net);
                            return;
                        }
                }
                GD.PushWarning("--open=power: no powered block in the world or ships (try --demo-ship)");
                break;
            case "help":
                Player.OpenHelp();
                break;
            case "debug" or "debug-console":
                DebugConsole.Open();
                break;
            case "welcome":
                ShowWelcome();
                break;
            case "menu" or "game-menu":
                OpenGameMenu();
                break;
            case "options":
                OpenGameMenu();
                OptionsMenu.Open(_menus);
                break;
            default:
                GD.PushWarning($"--open: unknown window '{which}', expected inventory, crafting, container, console, power, help or debug");
                break;
        }
    }

    // ---- IDebugConsoleHost ----

    Num.Vector3 IDebugConsoleHost.Position => ToNumerics(Player.GlobalPosition);
    Num.Vector3 IDebugConsoleHost.Velocity => ToNumerics(Player.WorldVelocity);
    Num.Vector3 IDebugConsoleHost.SpawnPosition => ToNumerics(_eye);

    void IDebugConsoleHost.Teleport(Num.Vector3 position) => Player.TeleportTo(ToGodot(position));

    bool IDebugConsoleHost.Noclip
    {
        get => Player.Motor.Noclip;
        set => Player.Motor.Noclip = value;
    }

    CvarStore IDebugConsoleHost.Cvars => Cvars;

    bool IDebugConsoleHost.TeleportToAim(float stopShort, out string message)
    {
        var eye = Player.GlobalPosition;
        var forward = -Player.GlobalTransform.Basis.Z;
        if (!Grids.Raycast(eye, forward, 256, out _, out var distance))
        {
            message = "Nothing aimed at within 256 m.";
            return false;
        }
        var spot = eye + forward * Math.Max(0, distance - stopShort);
        Player.TeleportTo(spot);
        message = FormattableString.Invariant($"Teleported {distance - stopShort:0.#} m along the aim, {stopShort:0.#} m short of the block.");
        return true;
    }

    string? IDebugConsoleHost.Bind(string arguments) => GameSettings.Bind(arguments);

    IReadOnlyList<string> IDebugConsoleHost.Bindings =>
        [.. GameInput.Bindings.Select(b => $"{b.Name,-22} {GameInput.KeyName(GameInput.KeyOf(b))}   ({b.Label})")];

    int IDebugConsoleHost.CreatureCount => Creatures.Count;

    int IDebugConsoleHost.ClearCreatures() => Creatures.Clear();

    string IDebugConsoleHost.SpawnCreature(Simulation.Creatures.CreatureKind kind) =>
        Creatures.SpawnNear(kind, Player.GlobalPosition, -Player.GlobalTransform.Basis.Z);

    bool IDebugConsoleHost.Respawn()
    {
        // The kill may have happened this very frame: let the camera notice it first.
        if (Suit is not { IsDead: true }) return false;
        Player.NoticeDeath();
        Player.Respawn();
        return true;
    }

    bool IDebugConsoleHost.TryReadConfig(string name, out string text, out string error) =>
        GameSettings.TryReadConfig(name, out text, out error);

    string? IDebugConsoleHost.WriteUserConfig() => GameSettings.WriteUserConfig();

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
    }

    IReadOnlyList<DebugShipSummary> IDebugConsoleHost.Ships =>
        Grids.Ships
            .Select(s =>
            {
                var com = s.ToGlobal(s.Mass.CenterOfMass.ToGodot());
                return new DebugShipSummary(s.Name.ToString(), s.BlockCount, s.Mass.Mass, ToNumerics(com), s.LinearVelocity.Length());
            })
            .ToList();

    bool IDebugConsoleHost.TryTeleportToShip(string? selector, out string message)
    {
        if (Grids.Ships.Count == 0)
        {
            message = "No ships in the world. Use 'spawnship' to build and launch one.";
            return false;
        }

        ShipGrid? chosen = null;
        if (string.IsNullOrWhiteSpace(selector))
        {
            chosen = Grids.Ships
                .OrderBy(s => s.ToGlobal(s.Mass.CenterOfMass.ToGodot()).DistanceSquaredTo(Player.GlobalPosition))
                .First();
        }
        else if (InvariantParsing.TryParseInt(selector, out int idx) && idx >= 1 && idx <= Grids.Ships.Count)
        {
            chosen = Grids.Ships[idx - 1];
        }
        else
        {
            chosen = Grids.Ships.FirstOrDefault(s => s.Name.ToString().Equals(selector, StringComparison.OrdinalIgnoreCase))
                  ?? Grids.Ships.FirstOrDefault(s => s.Name.ToString().Contains(selector, StringComparison.OrdinalIgnoreCase));
        }

        if (chosen is null)
        {
            message = $"Ship '{selector}' not found (use 'ships' to list active ships).";
            return false;
        }

        var com = chosen.ToGlobal(chosen.Mass.CenterOfMass.ToGodot());
        float offset = Math.Max(4f, chosen.LocalExtent.Radius + 3f);
        var spot = com + new Vector3(0f, 2f, offset);
        Player.TeleportTo(spot);
        Player.LookAt(com, Vector3.Up);
        message = FormattableString.Invariant($"Teleported beside {chosen.Name} ({spot.X:0.#}, {spot.Y:0.#}, {spot.Z:0.#}).");
        return true;
    }

    string IDebugConsoleHost.SpawnDemoShip()
    {
        int before = Grids.Ships.Count;
        if (!DemoShip())
            return "Could not build demo ship (no free space or missing hull/thruster blocks in itemset).";
        LaunchConsole();
        return Grids.Ships.Count > before
            ? FormattableString.Invariant($"Built and launched {Grids.Ships[^1].Name} ({Grids.Ships[^1].BlockCount} blocks, mass {Grids.Ships[^1].Mass.Mass:0.#}).")
            : "Built demo ship structure on the static grid.";
    }

    string IDebugConsoleHost.LaunchTargetedOrNearestShip()
    {
        int before = Grids.Ships.Count;
        LaunchConsole();
        return Grids.Ships.Count > before
            ? FormattableString.Invariant($"Launched {Grids.Ships[^1].Name} ({Grids.Ships[^1].BlockCount} blocks).")
            : "No unlaunched console found in the static world.";
    }

    int IDebugConsoleHost.ClearShips()
    {
        if (Player.PilotShip is not null)
            Player.TeleportTo(Player.GlobalPosition);
        var all = Grids.Ships.ToList();
        foreach (var ship in all)
            Grids.RemoveShip(ship);
        return all.Count;
    }

    string IDebugConsoleHost.ImportShip(string path)
    {
        try
        {
            var resolved = Path.GetFullPath(path);
            if (!File.Exists(resolved))
                return $"File not found: {path}";

            using var stream = File.OpenRead(resolved);
            var snapshot = SpaceboxStructureBridge.Import(stream, Path.GetFileNameWithoutExtension(resolved));

            var forward = -Player.GlobalTransform.Basis.Z;
            float distance = Math.Max(12f, snapshot.Size + 6f);
            var spawnPos = Player.GlobalPosition + forward * distance;

            var ship = Grids.AddShip(ShipGrid.SizeFor(snapshot.Size));
            ship.GlobalPosition = spawnPos;
            ship.RestoreMotion(snapshot with { Position = spawnPos.ToNumerics() });
            ship.Import(snapshot.Palette, snapshot.Cells, snapshot.Size);
            ship.ImportObjects(snapshot.Objects);
            ship.ImportTurned(snapshot.Turned);
            ship.ImportConsoles(snapshot.Consoles);
            ship.ImportContainers(snapshot.Containers);
            ship.FlushMeshes();

            if (ship.IsEmpty)
            {
                Grids.RemoveShip(ship);
                return "Imported structure was empty (no blocks loaded).";
            }

            return FormattableString.Invariant($"Imported {ship.Name} ({ship.BlockCount} blocks) from {Path.GetFileName(resolved)}.");
        }
        catch (Exception ex)
        {
            return $"Failed to import ship: {ex.Message}";
        }
    }

    string IDebugConsoleHost.ExportShip(string? selector, string path)
    {
        try
        {
            ShipGrid? chosen = null;
            if (string.IsNullOrWhiteSpace(selector))
            {
                chosen = Player.PilotShip ?? (Grids.Ships.Count > 0 ? Grids.Ships[0] : null);
            }
            else if (int.TryParse(selector.TrimStart('#'), System.Globalization.CultureInfo.InvariantCulture, out int index) && index >= 1 && index <= Grids.Ships.Count)
            {
                chosen = Grids.Ships[index - 1];
            }
            else
            {
                chosen = Grids.Ships.FirstOrDefault(s => s.Name.ToString().Equals(selector, StringComparison.OrdinalIgnoreCase))
                    ?? Grids.Ships.FirstOrDefault(s => s.Name.ToString().Contains(selector, StringComparison.OrdinalIgnoreCase));
            }

            if (chosen is null)
                return string.IsNullOrWhiteSpace(selector)
                    ? "No ship to export (pilot a ship or specify ship name / #index)."
                    : $"Ship '{selector}' not found. Use 'ships' to see active ships.";

            var resolved = Path.GetFullPath(path);
            if (!resolved.EndsWith(".sbs", StringComparison.OrdinalIgnoreCase))
                resolved += ".sbs";

            var dir = Path.GetDirectoryName(resolved);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var snapshot = chosen.ToSnapshot();
            using var stream = File.Create(resolved);
            SpaceboxStructureBridge.Export(snapshot, stream, "OpenCorneroids");

            return FormattableString.Invariant($"Exported {chosen.Name} ({chosen.BlockCount} blocks) to {Path.GetFileName(resolved)}.");
        }
        catch (Exception ex)
        {
            return $"Failed to export ship: {ex.Message}";
        }
    }

    string? IDebugConsoleHost.SaveWorld() => Save();

    string IDebugConsoleHost.Stress(StressRequest request) =>
        new StressBuilder(Grids, Player, Creatures).Build(request);

    public void Showcase()
    {
        var palette = Voxels.Palette;
        var singles = palette.GridIndices.ToList();
        var objects = palette.ObjectIndices
            .Select(b => (Block: b, Size: palette.Shape(b)!.RotatedSize(Orientation.Default)))
            .OrderByDescending(o => o.Size.Y).ThenBy(o => palette.Item(o.Block).ItemId).ToList();
        if (singles.Count == 0 && objects.Count == 0) return;

        int columns = Math.Max(10, (int)Math.Ceiling(Math.Sqrt(singles.Count * 16.0 / 9)));
        int rows = (singles.Count + columns - 1) / columns;
        int gridWidth = 2 * columns - 1, gridHeight = singles.Count == 0 ? 0 : 2 * rows - 1;
        const int Gap = 2;

        static float Distance(int width, int height) => Math.Max(10, Math.Max(height * 1.15f, width * 0.5f + 0.5f));
        var shelves = Shelves(objects.Select(o => o.Size).ToList(), Math.Max(gridWidth, objects.Count == 0 ? 0 : objects.Max(o => o.Size.X)));
        for (int width = shelves.Width + 1; objects.Count > 0 && width <= gridWidth * 4 + 64; width++)
        {
            var candidate = Shelves(objects.Select(o => o.Size).ToList(), width);
            if (Distance(Total(candidate).W, Total(candidate).H) < Distance(Total(shelves).W, Total(shelves).H)) shelves = candidate;
        }
        (int W, int H) Total((List<Int3> At, int Width, int Height) s) =>
            (Math.Max(gridWidth, s.Width), gridHeight + (objects.Count > 0 ? (gridHeight > 0 ? Gap : 0) + s.Height : 0));

        var (totalWidth, totalHeight) = Total(shelves);
        int distance = (int)Math.Ceiling(Distance(totalWidth, totalHeight));
        int cameraZ = VoxelWorld.Size - 2;
        int z = Math.Max(2, cameraZ - distance);
        int left = Mathf.RoundToInt(_eye.X - totalWidth / 2f), top = Mathf.RoundToInt(_eye.Y + totalHeight / 2f);

        for (int cz = z + 1; cz <= cameraZ + 1; cz++)
        for (int cy = top - totalHeight - 1; cy <= top; cy++)
        for (int cx = left - 1; cx <= left + totalWidth; cx++)
            Voxels.SetRaw(new Vector3I(cx, cy, cz), BlockPalette.Air);
        int depth = objects.Count == 0 ? 0 : objects.Max(o => o.Size.Z);
        int shelvesTop = top - gridHeight - (gridHeight > 0 ? Gap : 0);
        for (int cz = z + 1 - depth; cz <= z; cz++)
        for (int cy = shelvesTop - shelves.Height - 1; cy <= shelvesTop; cy++)
        for (int cx = left - 1; cx <= left + totalWidth; cx++)
            Voxels.SetRaw(new Vector3I(cx, cy, cz), BlockPalette.Air);
        Voxels.RebuildAll();

        int x0 = left + (totalWidth - gridWidth) / 2;
        for (int i = 0; i < singles.Count; i++)
            Voxels.Set(new Vector3I(x0 + i % columns * 2, top - 1 - i / columns * 2, z), singles[i]);

        int areaLeft = left + (totalWidth - shelves.Width) / 2, areaTop = shelvesTop;
        for (int i = 0; i < objects.Count; i++)
        {
            var (block, size) = objects[i];
            var at = shelves.At[i];
            var origin = new Int3(areaLeft + at.X, areaTop - at.Y, z + 1 - size.Z);
            if (Voxels.AddObject(block, origin, Orientation.Default, clearGrid: true) is null)
                GD.PushWarning($"Showcase: no room for {palette.Item(block).Name} at {origin}");
        }

        Player.Position = new Vector3(_eye.X, _eye.Y, cameraZ + 0.5f);
        Player.LookAt(new Vector3(left + totalWidth / 2f, top - totalHeight / 2f - totalHeight * 0.03f, z + 0.5f), Vector3.Up);
    }

    static (List<Int3> At, int Width, int Height) Shelves(List<Int3> sizes, int width)
    {
        var at = new List<Int3>(sizes.Count);
        int x = 0, shelfTop = 0, shelfHeight = 0, used = 0, shelfStart = 0;
        void CloseShelf()
        {
            for (int i = shelfStart; i < at.Count; i++) at[i] = at[i] with { Y = shelfTop + shelfHeight };
            shelfStart = at.Count;
        }
        foreach (var size in sizes)
        {
            if (x > 0 && x + size.X > width)
            {
                CloseShelf();
                shelfTop += shelfHeight + 1;
                (x, shelfHeight) = (0, 0);
            }
            at.Add(new Int3(x, 0, 0));
            used = Math.Max(used, x + size.X);
            x += size.X + 1;
            shelfHeight = Math.Max(shelfHeight, size.Y);
        }
        CloseShelf();
        return (at, used, shelfTop + shelfHeight);
    }

    public void OpenDoors()
    {
        int refused = 0;
        foreach (var grid in Grids.All)
        {
            grid.AutoCloseDoors = false;
            refused += grid.OpenAllDoors(cells => PlayerMotor.BodyOverlaps(grid, Player.GlobalPosition, cells));
        }
        if (refused > 0) GD.PushWarning($"--open-doors: {refused} door(s) left shut because the player is in the way");
    }

    public void DropInFront(IEnumerable<(int ItemId, int Count)> items)
    {
        if (_drops is null) return;
        var at = Player.GlobalPosition - Player.GlobalTransform.Basis.Z;
        foreach (var (itemId, count) in items) _drops.Drop(itemId, count, at);
    }

    FloatingItems? _drops;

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

    readonly Random _spillRandom = new();

    /// <summary>
    /// A broken chest throws out what it held, as in the original (<c>sv_container_spill</c>): every stack floats away
    /// from the block's centre in a random direction at <c>sv_container_spill_speed_min</c>..<c>_max</c>, out of reach
    /// of pickup for <c>sv_container_spill_pickup_delay</c>. In creative mode too (ours): the contents float there to
    /// be picked up into the survival inventory rather than being lost with the block.
    /// </summary>
    void SpillContainer(Vector3 at, IReadOnlyList<ItemStack> stacks)
    {
        if (!Cvars.Bool(Simulation.Settings.Cvars.ContainerSpill)) return;
        var drops = EnsureDrops();
        float min = Cvars.Float(Simulation.Settings.Cvars.ContainerSpillSpeedMin);
        float max = Cvars.Float(Simulation.Settings.Cvars.ContainerSpillSpeedMax);
        double delay = Cvars.Get(Simulation.Settings.Cvars.ContainerSpillPickupDelay);
        foreach (var stack in stacks)
            drops.Drop(stack.ItemId, stack.Quantity, at, ContainerSpill.Velocity(_spillRandom, min, max).ToGodot(), delay);
    }

    /// <summary>Stacks of loaded chests that found no slot, with where they belong; released on the first frame.</summary>
    readonly List<(Vector3 At, ItemStack Stack)> _chestLeftovers = [];

    /// <summary>
    /// Keeps what a grid's saved chests gave back on load (a chest that became smaller, or one whose block is gone), with
    /// the chest's position, for <see cref="ReleaseChestLeftovers"/>. Positions are taken now: an emptied ship is removed
    /// right after.
    /// </summary>
    /// <returns>How many saved chests were not restored.</returns>
    int KeepChestLeftovers(BlockGrid grid, ContainerLoad load)
    {
        foreach (var (cell, stack) in load.Leftovers)
            _chestLeftovers.Add((grid.Transform * ((Vector3)cell.ToGodot() + new Vector3(0.5f, 0.5f, 0.5f)), stack));
        return load.Dropped;
    }

    /// <summary>
    /// Ours: the leftovers of loaded chests go into the survival inventory (in either mode), and only what does not fit
    /// there floats where the chest was, like any floating item for <c>sv_item_lifetime</c>; the original empties a
    /// chest whose size changed.
    /// </summary>
    void ReleaseChestLeftovers()
    {
        foreach (var (at, stack) in _chestLeftovers)
        {
            int left = Inventory.Add(stack.ItemId, stack.Quantity);
            if (left > 0) EnsureDrops().Drop(stack.ItemId, left, at);
        }
        _chestLeftovers.Clear();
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

    /// <summary>
    /// <c>--open=container</c>, needing no aiming: the chest nearest the player in any grid, or when there is none a
    /// demo chest of the itemset's first container block (5 x 4 by default) that belongs to no block, so its contents
    /// go when the window closes.
    /// </summary>
    void OpenAnyContainer()
    {
        var eye = Player.GlobalPosition;
        (BlockGrid Grid, Int3 Cell, ContainerComponent Container)? nearest = null;
        float best = float.PositiveInfinity;
        void Consider(BlockGrid grid, Int3 cell, ContainerComponent container, Vector3 local)
        {
            float distance = grid.ToGlobal(local).DistanceSquaredTo(eye);
            if (distance >= best) return;
            best = distance;
            nearest = (grid, cell, container);
        }
        foreach (var grid in Grids.All)
        {
            foreach (var (cell, block) in grid.Blocks())
                if (grid.Palette.Item(block).Get<ContainerComponent>() is { } container)
                    Consider(grid, cell.ToInt3(), container, (Vector3)cell + new Vector3(0.5f, 0.5f, 0.5f));
            foreach (var obj in grid.Objects)
                if (grid.Palette.Item(obj.Block).Get<ContainerComponent>() is { } container)
                    Consider(grid, obj.Origin, container, (Vector3)obj.Origin.ToGodot());
        }
        if (nearest is { } found)
        {
            Player.OpenContainer(found.Grid, found.Cell, found.Container);
            return;
        }
        var demo = Itemset.Items.Select(i => i.Get<ContainerComponent>()).FirstOrDefault(c => c is not null) ?? new ContainerComponent(5, 4);
        GD.PushWarning("--open=container: no container block in the world or ships; showing an empty demo chest");
        Player.OpenContainerWindow(Inventory.ForItemset(Itemset, ContainerRules.SlotCount(demo)), ContainerRules.Size(demo).Width);
    }

    public void SelectItem(int itemId)
    {
        for (int i = 0; i < Inventory.HotbarSize; i++)
        {
            if (Inventory.Slots[i]?.ItemId != itemId) continue;
            Player.Mode.Select(i);
            return;
        }
        GD.PushWarning($"--select: item {itemId} is not in the hotbar");
    }

    public bool Preview(int itemId)
    {
        if (Voxels.Palette.IndexOf(itemId) is not { } block)
        {
            GD.PushWarning($"--preview: item {itemId} is not a placeable block in {Itemset.Header.Name}");
            return false;
        }
        if (!Player.Mode.TrySelectBlock(block))
        {
            Inventory.Add(itemId, 1);
            if (!Player.Mode.TrySelectBlock(block)) GD.PushWarning($"--preview: could not put item {itemId} in the hotbar");
        }
        var eye = Player.GlobalPosition;
        var basis = Player.GlobalTransform.Basis;
        (Vector3I Hit, Vector3I Before)? fallback = null;
        for (int ring = 0; ring <= 16; ring++)
        for (int step = 0; step < (ring == 0 ? 1 : 18); step++)
        {
            float radius = Mathf.DegToRad(ring * 1.5f), angle = Mathf.DegToRad(step * 20f);
            var direction = (-basis.Z + basis.X * Mathf.Tan(radius) * Mathf.Cos(angle) + basis.Y * Mathf.Tan(radius) * Mathf.Sin(angle)).Normalized();
            if (!VoxelRaycast.Cast(Voxels, eye, direction, 4 * VoxelWorld.Size, out var hit, out var before) || hit == before) continue;
            fallback ??= (hit, before);
            if (Player.Mode.PlanObject(new Vector3(-100, -100, -100), new Aim(Voxels, hit, before)) is not { Placeable: true }) continue;
            if (Frame(hit, before, requirePlaceable: true)) return true;
        }
        if (fallback is { } f && Frame(f.Hit, f.Before, requirePlaceable: false)) return true;
        GD.PushWarning("--preview: the camera is not looking at any block");
        return false;
    }

    /// <summary>
    /// <c>--preview-space</c>: selects <paramref name="itemId"/> and positions the camera aiming into empty space near
    /// the first ship (if any, so the red attachment line to its centre of mass shows clearly) or into open space.
    /// </summary>
    public bool PreviewSpace(int itemId)
    {
        if (Voxels.Palette.IndexOf(itemId) is not { } block)
        {
            GD.PushWarning($"--preview-space: item {itemId} is not a placeable block in {Itemset.Header.Name}");
            return false;
        }
        if (!Player.Mode.TrySelectBlock(block))
        {
            Inventory.Add(itemId, 1);
            if (!Player.Mode.TrySelectBlock(block)) GD.PushWarning($"--preview-space: could not put item {itemId} in the hotbar");
        }
        Player.PinnedAim = null;
        if (Grids.Ships.Count > 0)
        {
            var ship = Grids.Ships[^1];
            var com = ship.GlobalTransform * ship.Mass.CenterOfMass.ToGodot();
            float rad = ship.LocalExtent.Radius;
            // Stand near the front-right of the ship and aim alongside its hull into empty space (~7 m off the hull,
            // well within the 16-unit attachment range, without hitting any block along the placement ray).
            var camPos = com + new Vector3(rad + 1.5f, 1.5f, rad + 2.5f);
            var aimPoint = com + new Vector3(rad + 1.2f, 0.5f, 0f);
            LookFrom(camPos, aimPoint);
            Player.Mode.View = (Player.GlobalPosition, -Player.GlobalTransform.Basis.Z, Vector3.Zero);
            return true;
        }
        // Without a ship, step into open space (> 16 units from rock) so --place starts a new floating ship.
        var openSpot = new Vector3(8f, 8f, 8f);
        if (!PlayerMotor.BodyOverlaps(openSpot, Voxels.IsSolid))
            LookFrom(openSpot, openSpot + new Vector3(0, 0, -4f));
        Player.Mode.View = (Player.GlobalPosition, -Player.GlobalTransform.Basis.Z, Vector3.Zero);
        return true;
    }

    public void PlaceSpacePreviewed()
    {
        int shipsBefore = Grids.Ships.Count;
        Player.Mode.View = (Player.GlobalPosition, -Player.GlobalTransform.Basis.Z, Vector3.Zero);
        Player.Mode.PlaceInSpace(Player.GlobalPosition);
        GD.Print(Grids.Ships.Count > shipsBefore
            ? $"--place: started floating ship {Grids.Ships[^1].Name} at {Grids.Ships[^1].Position}"
            : "--place: placed block in space attached to nearest grid");
    }

    bool Frame(Vector3I hit, Vector3I before, bool requirePlaceable)
    {
        Vector3 min, size;
        var aim = new Aim(Voxels, hit, before);
        if (Player.Mode.PlanObject(new Vector3(-100, -100, -100), aim) is { } plan)
        {
            size = plan.Shape.RotatedSize(plan.Orientation).ToVector3().ToGodot();
            min = plan.Origin.ToGodot();
        }
        else
        {
            (min, size) = (before, Vector3.One);
        }
        var view = BestView(min + size * 0.5f, size, (Vector3)(before - hit), [40, 60, 20],
            position => !requirePlaceable || Player.Mode.PlanObject(position, aim) is { Placeable: true });
        if (view is not { } chosen || (requirePlaceable && !chosen.MostlySeen)) return false;
        LookFrom(chosen.Position, min + size * 0.5f);
        Player.PinnedAim = aim;
        GD.Print($"--preview: aiming at the face of {hit} towards {before}, camera at {Coordinates(chosen.Position)} " +
                 $"({chosen.Seen} footprint points in sight)");
        return true;
    }

    public bool Focus(int itemId)
    {
        var block = Voxels.Palette.IndexOf(itemId);
        var obj = block is { } b ? Voxels.Objects.Where(o => o.Block == b).MinBy(o => o.Id) : null;
        if (obj is null)
        {
            GD.PushWarning($"--focus: no placed multi-block of item {itemId} in this world");
            return false;
        }
        var cells = obj.Footprint.ToList();
        var min = cells.Aggregate((a, c) => new Vector3I(Math.Min(a.X, c.X), Math.Min(a.Y, c.Y), Math.Min(a.Z, c.Z)));
        var max = cells.Aggregate((a, c) => new Vector3I(Math.Max(a.X, c.X), Math.Max(a.Y, c.Y), Math.Max(a.Z, c.Z)));
        var size = (Vector3)(max - min + Vector3I.One);
        var center = (Vector3)min + size * 0.5f;
        var toCamera = Player.GlobalPosition - center;
        var axis = toCamera.Abs().MaxAxisIndex();
        var normal = Vector3I.Zero;
        normal[(int)axis] = toCamera[(int)axis] >= 0 ? 1 : -1;
        if (BestView(center, size, (Vector3)normal, [70, 55, 40], _ => true) is not { } chosen)
        {
            GD.PushWarning($"--focus: no open viewpoint near {Voxels.Palette.Item(obj.Block).Name} at {obj.Origin}");
            return false;
        }
        LookFrom(chosen.Position, center);
        GD.Print($"--focus: {Voxels.Palette.Item(obj.Block).Name} at {obj.Origin}, camera at {Coordinates(chosen.Position)}");
        return true;
    }

    (Vector3 Position, int Seen, bool MostlySeen)? BestView(Vector3 center, Vector3 size, Vector3 normal, float[] elevations, Func<Vector3, bool> accept)
    {
        float distance = Math.Max(4f, size.Length() * 0.5f / Mathf.Sin(Mathf.DegToRad(37.5f)) * 1.25f);
        var t1 = Mathf.Abs(normal.Y) > 0.5f ? Vector3.Right : Vector3.Up;
        var t2 = normal.Cross(t1);

        var points = new List<Vector3> { center };
        for (int i = 0; i < 8; i++)
            points.Add(center + new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1) * (size * 0.5f - Vector3.One * 0.3f));

        (Vector3 Position, int Seen)? best = null;
        foreach (var elevation in elevations)
        for (int a = 0; a < 8; a++)
        {
            float e = Mathf.DegToRad(elevation), azimuth = Mathf.DegToRad(30 + a * 45);
            var direction = normal * Mathf.Sin(e) + (t1 * Mathf.Cos(azimuth) + t2 * Mathf.Sin(azimuth)) * Mathf.Cos(e);
            var position = center + direction * distance;
            if (!VoxelWorld.InBounds(new Vector3I(Mathf.FloorToInt(position.X), Mathf.FloorToInt(position.Y), Mathf.FloorToInt(position.Z))) ||
                PlayerMotor.BodyOverlaps(position, Voxels.IsSolid) || !accept(position))
                continue;
            int seen = points.Count(p => !VoxelRaycast.Cast(Voxels, position, p - position, position.DistanceTo(p) - 0.05f, out _, out _));
            if (best is null || seen > best.Value.Seen) best = (position, seen);
            if (seen == points.Count) break;
        }
        return best is { } b ? (b.Position, b.Seen, b.Seen > points.Count / 2) : null;
    }

    static string Coordinates(Vector3 p) => FormattableString.Invariant($"{p.X:0.#}, {p.Y:0.#}, {p.Z:0.#}");

    void LookFrom(Vector3 position, Vector3 target)
    {
        Player.Position = position;
        var view = (target - position).Normalized();
        Player.LookAt(target, Mathf.Abs(view.Y) > 0.99f ? Vector3.Forward : Vector3.Up);
    }

    public void PlacePreviewed()
    {
        int revisionBefore = Voxels.Revision;
        int objectsBefore = Voxels.Objects.Count;
        var targetCell = Player.PinnedAim?.Before;
        Player.PlaceAtAim();
        Player.PinnedAim = null;
        var outcome = PlacementDetectionRules.Detect(revisionBefore, Voxels.Revision, objectsBefore, Voxels.Objects.Count);
        string? name = null;
        string? coords = null;
        if (outcome == PlacementOutcomeKind.ObjectPlaced && Voxels.Objects.MaxBy(o => o.Id) is { } placedObj)
        {
            name = Voxels.Palette.Item(placedObj.Block).Name;
            coords = FormattableString.Invariant($"({placedObj.Origin.X}, {placedObj.Origin.Y}, {placedObj.Origin.Z})");
        }
        else if (outcome == PlacementOutcomeKind.BlockPlaced && targetCell is { } cell)
        {
            ushort block = Voxels.Get(cell);
            name = block != BlockPalette.Air ? Voxels.Palette.Item(block).Name : null;
            coords = FormattableString.Invariant($"({cell.X}, {cell.Y}, {cell.Z})");
        }
        GD.Print(PlacementDetectionRules.FormatMessage(outcome, name, coords));
    }

    // ---- ship hooks ----

    public bool DemoShip()
    {
        var palette = Voxels.Palette;
        ushort? First(Func<ushort, bool> where) => palette.Indices.Where(where).OrderBy(i => palette.Item(i).ItemId).Select(i => (ushort?)i).FirstOrDefault();
        bool Has<T>(ushort b) where T : class, IItemComponent => palette.Item(b).Get<T>() is not null;

        var hull = First(b => !palette.IsObject(b) && !palette.IsCutout(b) && palette.Item(b).Components.Count == 0 && palette.Item(b).Block!.Power is null);
        if (hull is not { } hullBlock)
        {
            GD.PushWarning("--demo-ship: the itemset has no plain opaque single-cell block to build a hull from");
            return false;
        }
        var console = palette.Indices
            .Where(b => palette.Item(b).Get<ConsoleComponent>() is { GunsOnly: false })
            .OrderBy(b => palette.IsObject(b))
            .ThenByDescending(b => palette.Item(b).Get<ConsoleComponent>()!.Buttons)
            .ThenBy(b => palette.Item(b).ItemId)
            .Select(b => (ushort?)b).FirstOrDefault()
            ?? palette.Indices.Where(Has<ConsoleComponent>).OrderBy(b => palette.IsObject(b)).ThenBy(b => palette.Item(b).ItemId)
                .Select(b => (ushort?)b).FirstOrDefault();
        var power = palette.Indices.Where(b => palette.Item(b).Block!.Power > 0).OrderByDescending(b => palette.Item(b).Block!.Power)
            .ThenBy(b => palette.Item(b).ItemId).Select(b => (ushort?)b).FirstOrDefault();
        var thruster = palette.ObjectIndices.Where(Has<ThrusterComponent>)
            .OrderBy(b => palette.Shape(b)!.Size.Volume).ThenBy(b => palette.Item(b).ItemId).Select(b => (ushort?)b).FirstOrDefault();
        if (console is null) GD.PushWarning("--demo-ship: the itemset has no console block; the ship can't be launched");
        if (power is null) GD.PushWarning("--demo-ship: the itemset has no power supply block");
        if (thruster is null) GD.PushWarning("--demo-ship: the itemset has no multi-block thruster");

        var hullSize = new Vector3I(5, 3, 7);
        int reach = 1 + new[] { thruster, power }.OfType<ushort>().Select(b => palette.Shape(b) is { } shape ? Math.Max(shape.Size.X, Math.Max(shape.Size.Y, shape.Size.Z)) : 1)
            .DefaultIfEmpty(1).Max();
        if (FindFreeBox(hullSize, reach) is not { } min)
        {
            GD.PushWarning("--demo-ship: no free space near the spawn");
            return false;
        }

        var cells = new List<(Vector3I, ushort)>();
        for (int z = 0; z < hullSize.Z; z++)
        for (int y = 0; y < hullSize.Y; y++)
        for (int x = 0; x < hullSize.X; x++)
            cells.Add((min + new Vector3I(x, y, z), hullBlock));
        int cx = min.X + hullSize.X / 2, top = min.Y + hullSize.Y - 1, cy = min.Y + hullSize.Y / 2;
        var consoleCell = new Vector3I(cx, top, min.Z);
        var consoleOrigin = consoleCell;
        if (console is { } c && !palette.IsObject(c)) cells[cells.FindIndex(e => e.Item1 == consoleCell)] = (consoleCell, c);
        if (power is { } pw && !palette.IsObject(pw))
        {
            var cell = new Vector3I(cx, top, min.Z + hullSize.Z / 2);
            cells[cells.FindIndex(e => e.Item1 == cell)] = (cell, pw);
        }
        Voxels.SetCells(cells);

        int placed = 0, wanted = 0;
        var placedObjects = new List<WorldObject>();
        WorldObject? PlaceAgainst(ushort block, Vector3I placeCell, Vector3I normal, Orientation o)
        {
            wanted++;
            var origin = palette.Shape(block)!.AnchorFor(placeCell.ToInt3(), normal.ToInt3(), o);
            if (Voxels.ObjectProblem(block, origin, o) is { } problem)
            {
                GD.PushWarning($"--demo-ship: {palette.Item(block).Name} at {origin}: {problem}");
                return null;
            }
            if (Voxels.AddObject(block, origin, o) is { } added)
            {
                placed++;
                placedObjects.Add(added);
                return added;
            }
            return null;
        }
        if (console is { } co && palette.IsObject(co))
        {
            if (PlaceAgainst(co, consoleCell + Vector3I.Up, Vector3I.Up, Orientation.Default) is { } consoleObj)
            {
                consoleOrigin = consoleObj.Origin.ToGodot();
                consoleCell = consoleObj.ModelCells.First();
            }
        }
        if (power is { } p && palette.IsObject(p))
            PlaceAgainst(p, new Vector3I(cx, top + 1, min.Z + hullSize.Z / 2 - 1), Vector3I.Up, Orientation.Default);

        var mountedThrusters = new Dictionary<Vector3I, List<WorldObject>>();
        if (thruster is { } t)
        {
            var mounts = new (Vector3I Normal, Vector3I[] Cells)[]
            {
                (Vector3I.Right, [new(min.X + hullSize.X, cy, min.Z + 1), new(min.X + hullSize.X, cy, min.Z + hullSize.Z - 2)]),
                (Vector3I.Left, [new(min.X - 1, cy, min.Z + 1), new(min.X - 1, cy, min.Z + hullSize.Z - 2)]),
                (Vector3I.Up, [new(min.X, top + 1, min.Z + hullSize.Z - 2), new(min.X + hullSize.X - 1, top + 1, min.Z + 1)]),
                (Vector3I.Down, [new(min.X, min.Y - 1, min.Z + 1), new(min.X + hullSize.X - 1, min.Y - 1, min.Z + hullSize.Z - 2)]),
                (Vector3I.Back, [new(min.X + 1, cy, min.Z + hullSize.Z), new(min.X + hullSize.X - 2, cy, min.Z + hullSize.Z)]),
                (Vector3I.Forward, [new(min.X + 1, cy, min.Z - 1), new(min.X + hullSize.X - 2, cy, min.Z - 1)]),
            };
            var shape = palette.Shape(t)!;
            var component = palette.Item(t).Get<ThrusterComponent>()!;
            foreach (var (normal, at) in mounts)
            {
                var outward = normal.ToInt3().ToVector3();
                var turned = Orientation.All.FirstOrDefault(turn =>
                    System.Numerics.Vector3.Distance(ThrusterMount.FromShape(shape, Int3.Zero, turn, component).LocalFlameDirection, outward) < 1e-3f);
                var list = new List<WorldObject>();
                foreach (var cell in at)
                    if (PlaceAgainst(t, cell, normal, turned) is { } addedThruster)
                        list.Add(addedThruster);
                mountedThrusters[normal] = list;
            }
        }
        _demoConsole = console is null ? null : consoleCell;
        int cables = WireDemoShip(cells.Where(c => c.Item2 == hullBlock).Select(c => c.Item1).ToHashSet(),
            cells.Where(c => c.Item2 != hullBlock).Select(c => c.Item1).Concat(placedObjects.SelectMany(o => o.ModelCells)));

        // Pre-bind the demo ship's console colour groups so W/S/A/D/Space fly and yaw it immediately in original console mode.
        if (console is { } cIdx && palette.Item(cIdx).Get<ConsoleComponent>() is { GunsOnly: false } cComp)
        {
            var cid = consoleOrigin.ToInt3();
            int buttons = cComp.Buttons;
            void BindGroup(int groupIdx, string key, params WorldObject?[] targets)
            {
                if (groupIdx >= ConsoleBinding.ClampGroupCount(buttons)) return;
                Voxels.Consoles.AssignKey(cid, buttons, false, groupIdx, key);
                var state = Voxels.Consoles.GetOrCreate(cid, buttons, false);
                foreach (var targetObj in targets)
                {
                    if (targetObj is null) continue;
                    // Cycle until it lands in groupIdx.
                    while (state.GroupOf(targetObj.Origin) != groupIdx)
                        if (Voxels.Consoles.CycleTarget(cid, buttons, false, targetObj.Origin, isThruster: true, isGun: false) < 0)
                            break;
                }
            }
            if (mountedThrusters.TryGetValue(Vector3I.Back, out var back))
                BindGroup(0, "W", [.. back]);
            if (mountedThrusters.TryGetValue(Vector3I.Forward, out var front))
                BindGroup(1, "S", [.. front]);
            if (mountedThrusters.TryGetValue(Vector3I.Right, out var right) && mountedThrusters.TryGetValue(Vector3I.Left, out var left))
            {
                BindGroup(2, "A", right.ElementAtOrDefault(0), left.ElementAtOrDefault(1));
                BindGroup(3, "D", left.ElementAtOrDefault(0), right.ElementAtOrDefault(1));
            }
            if (mountedThrusters.TryGetValue(Vector3I.Down, out var down))
                BindGroup(4, "Space", [.. down]);
        }

        var center = (Vector3)min + (Vector3)hullSize * 0.5f;
        var eyeAt = center + new Vector3(0.55f, 0.45f, 1).Normalized() * 20;
        if (VoxelWorld.InBounds((Vector3I)eyeAt.Floor()) && !PlayerMotor.BodyOverlaps(eyeAt, Voxels.IsSolid))
            LookFrom(eyeAt, center);
        else if (BestView(center, (Vector3)hullSize + Vector3.One * 2, new Vector3(0.55f, 0.45f, 1).Normalized(), [65, 50, 80], _ => true) is { } view)
            LookFrom(view.Position, center);
        GD.Print($"--demo-ship: hull of {palette.Item(hullBlock).Name} at {min}, console {(console is { } k ? palette.Item(k).Name : "none")}, " +
                 $"power {(power is { } w ? palette.Item(w).Name : "none")}, {placed} of {wanted} multi-blocks placed, {cables} cable blocks");
        return true;
    }

    int WireDemoShip(HashSet<Vector3I> hull, IEnumerable<Vector3I> poweredCells)
    {
        var palette = Voxels.Palette;
        var cable = palette.GridIndices
            .Where(b => palette.Item(b).Block!.Power is <= 0 && palette.Item(b).Components.Count == 0 && !palette.IsCutout(b))
            .OrderBy(b => Math.Abs(palette.Item(b).Block!.Power!.Value)).ThenBy(b => palette.Item(b).ItemId)
            .Select(b => (ushort?)b).FirstOrDefault();
        if (cable is not { } cableBlock)
        {
            GD.PushWarning("--demo-ship: the itemset has no cable-like power block; the thrusters stay unpowered");
            return 0;
        }

        var groups = new List<(HashSet<Vector3I> Cells, int Power)>();
        foreach (var cell in poweredCells.Distinct())
        {
            if (Voxels.ObjectAt(cell) is { } obj)
            {
                if (palette.Item(obj.Block).Block!.Power is not { } objectPower || groups.Any(g => g.Cells.Contains(cell))) continue;
                groups.Add((obj.ModelCells.ToHashSet(), objectPower));
            }
            else if (palette.Item(Voxels.Get(cell)).Block!.Power is { } cellPower)
                groups.Add(([cell], cellPower));
        }
        int source = groups.FindIndex(g => g.Power > 0);
        if (source < 0) return 0;

        var reached = new HashSet<Vector3I>(groups[source].Cells);
        var laid = new List<Vector3I>();
        var rest = groups.Where((_, i) => i != source).Select(g => g.Cells)
            .OrderBy(g => g.Min(c => reached.Min(r => (c - r).Abs().X + (c - r).Abs().Y + (c - r).Abs().Z))).ToList();
        foreach (var target in rest)
        {
            if (Route(reached, hull, target) is not { } path)
            {
                GD.PushWarning($"--demo-ship: no hull path for power to the block at {target.First()}");
                continue;
            }
            laid.AddRange(path);
            reached.UnionWith(path);
            reached.UnionWith(target);
            hull.ExceptWith(path);
        }
        Voxels.SetCells(laid.Select(c => (c, cableBlock)).ToList());
        return laid.Count;
    }

    static readonly Vector3I[] FaceSteps = [Vector3I.Right, Vector3I.Left, Vector3I.Up, Vector3I.Down, Vector3I.Back, Vector3I.Forward];

    static List<Vector3I>? Route(HashSet<Vector3I> from, HashSet<Vector3I> through, HashSet<Vector3I> to)
    {
        bool Touches(Vector3I c) => FaceSteps.Any(s => to.Contains(c + s));
        if (from.Any(Touches)) return [];
        var previous = new Dictionary<Vector3I, Vector3I?>();
        var queue = new Queue<Vector3I>();
        foreach (var start in from)
            foreach (var step in FaceSteps)
                if (through.Contains(start + step) && previous.TryAdd(start + step, null)) queue.Enqueue(start + step);
        while (queue.Count > 0)
        {
            var cell = queue.Dequeue();
            if (Touches(cell))
            {
                var path = new List<Vector3I>();
                for (Vector3I? at = cell; at is { } c; at = previous[c]) path.Add(c);
                return path;
            }
            foreach (var step in FaceSteps)
                if (through.Contains(cell + step) && previous.TryAdd(cell + step, cell)) queue.Enqueue(cell + step);
        }
        return null;
    }

    const int DemoClearAhead = 40;

    Vector3I? FindFreeBox(Vector3I size, int margin)
    {
        var basis = Player.GlobalTransform.Basis;
        var start = _eye - basis.Z * 14 - basis.X * 6 - (Vector3)size * 0.5f;
        bool Free(Vector3I p) => !Voxels.IsSolid(p) && !Voxels.IsReserved(p) && !PlayerMotor.BodyOccupies(Player.GlobalPosition, p);
        Vector3I? nearest = null;
        for (int ring = 0; ring <= 16; ring++)
        for (int dy = -ring; dy <= ring; dy++)
        for (int dx = -ring; dx <= ring; dx++)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != ring) continue;
            var min = (Vector3I)(start + basis.X * dx * 3 + basis.Y * dy * 3).Round();
            bool free = true;
            for (int z = -margin; z < size.Z + margin && free; z++)
            for (int y = -margin; y < size.Y + margin && free; y++)
            for (int x = -margin; x < size.X + margin && free; x++)
            {
                var p = min + new Vector3I(x, y, z);
                free = VoxelWorld.InBounds(p) && Free(p);
            }
            if (!free) continue;
            nearest ??= min;
            bool clear = true;
            for (int z = -margin - 1; z >= -DemoClearAhead && clear; z--)
            for (int y = -margin; y < size.Y + margin && clear; y++)
            for (int x = -margin; x < size.X + margin && clear; x++)
            {
                var p = min + new Vector3I(x, y, z);
                clear = !VoxelWorld.InBounds(p) || Free(p);
            }
            if (clear) return min;
        }
        return nearest;
    }

    public void LaunchConsole()
    {
        var palette = Voxels.Palette;
        var cell = _demoConsole;
        if (cell is null)
        {
            var eye = Player.GlobalPosition;
            var consoles = Voxels.Blocks().Where(b => palette.Item(b.Block).Get<ConsoleComponent>() is not null).Select(b => b.Cell)
                .Concat(Voxels.Objects.Where(o => palette.Item(o.Block).Get<ConsoleComponent>() is not null).Select(o => o.ModelCells.First()));
            cell = consoles.Select(c => (Vector3I?)c).MinBy(c => ((Vector3)c!.Value).DistanceSquaredTo(eye));
        }
        if (cell is not { } at)
        {
            GD.PushWarning("--launch: there is no console in the static world");
            return;
        }
        int ships = Grids.Ships.Count;
        Player.PinnedAim = new Aim(Voxels, at, at + Vector3I.Up);
        Player.InteractAtAim();
        Player.PinnedAim = null;
        GD.Print(Grids.Ships.Count > ships ? $"--launch: launched {Grids.Ships[^1].Name}" : "--launch: nothing launched (see the HUD message)");
    }

    public void TurnShips(float degrees)
    {
        foreach (var ship in Grids.Ships)
        {
            var pivot = ship.ToGlobal(ship.Mass.CenterOfMass.ToGodot());
            var turn = new Transform3D(new Basis(Vector3.Up, Mathf.DegToRad(degrees)), Vector3.Zero);
            var around = new Transform3D(Basis.Identity, pivot) * turn * new Transform3D(Basis.Identity, -pivot);
            ship.GlobalTransform = around * ship.GlobalTransform;
        }
    }

    public bool PilotFirstShip(FlyCamera.PilotView view)
    {
        if (!Grids.Ships.Any(static s => !s.IsAsteroid))
        {
            GD.PushWarning("--pilot: there is no ship (use --demo-ship --launch)");
            return false;
        }
        var chosen = PilotShipSelector.PickFirstPilotable(Grids.Ships, static s => s.IsAsteroid, PoweredConsolesOf);
        Player.View = view;
        if (chosen is not { } pick || !Player.Sit(pick.Ship, pick.ConsoleCell))
        {
            GD.PushWarning("--pilot: no ship has a powered console");
            return false;
        }
        GD.Print($"--pilot: piloting {pick.Ship.Name} from its console at {pick.ConsoleCell}, {view} view");
        return true;
    }

    static IEnumerable<Vector3I> PoweredConsolesOf(ShipGrid ship)
    {
        var palette = ship.Palette;
        foreach (var (cell, block) in ship.Blocks())
        {
            if (palette.Item(block).Get<ConsoleComponent>() is not null &&
                ship.Systems.IsBlockActive(new BlockTarget(ship, cell, null)))
                yield return cell;
        }
        foreach (var obj in ship.Objects.OrderBy(o => o.Id))
        {
            if (palette.Item(obj.Block).Get<ConsoleComponent>() is not null &&
                ship.Systems.IsBlockActive(new BlockTarget(ship, obj.Origin.ToGodot(), obj)))
                yield return obj.Origin.ToGodot();
        }
    }

    static (Vector3I Cell, ushort Block)? FindFirstBlock(BlockGrid grid, Func<ushort, bool> match)
    {
        foreach (var (cell, block) in grid.Blocks())
            if (match(block)) return (cell, block);
        foreach (var obj in grid.Objects)
            if (match(obj.Block)) return (obj.Origin.ToGodot(), obj.Block);
        return null;
    }

    public bool BindFirstConsole(bool closeUp)
    {
        foreach (var grid in Grids.Ships.Cast<BlockGrid>().Append(Voxels))
        {
            if (FindFirstBlock(grid, b => grid.Palette.Item(b).Get<ConsoleComponent>() is not null) is not { } console)
                continue;
            var foundCell = console.Cell;
            var comp = grid.Palette.Item(console.Block).Get<ConsoleComponent>()!;

            Player.EquipConsoleBindTool(grid, foundCell, comp);
            if (grid is ShipGrid ship)
            {
                var com = ship.ToGlobal(ship.Mass.CenterOfMass.ToGodot());
                if (closeUp)
                {
                    var consoleCenter = ship.ToGlobal((Vector3)foundCell + new Vector3(0.5f, 0.5f, 0.5f));
                    var deckEye = consoleCenter + new Vector3(0f, 1.15f, 1.0f);
                    var thrusterObj = ship.Objects
                        .Where(o => ship.Palette.Item(o.Block).Get<ThrusterComponent>() is not null)
                        .OrderBy(o => ship.ToGlobal(o.ModelBox.GetCenter()).DistanceSquaredTo(deckEye))
                        .FirstOrDefault();
                    if (thrusterObj is not null)
                    {
                        var targetWorld = ship.ToGlobal(thrusterObj.ModelBox.GetCenter());
                        LookFrom(deckEye, targetWorld);
                    }
                }
                else
                {
                    var eyePos = com + new Vector3(0.65f, 0.42f, 0.85f).Normalized() * (ship.LocalExtent.Radius * 1.45f + 2.2f);
                    LookFrom(eyePos, com);
                }
            }
            GD.Print($"--bind-console: equipped binding tool for console at {foundCell} ({(closeUp ? "close" : "wide")})");
            return true;
        }
        GD.PushWarning("--bind-console: no console block in the world or ships (try --demo-ship)");
        return false;
    }

    public bool BindFirstCamera()
    {
        foreach (var grid in Grids.Ships.Cast<BlockGrid>().Append(Voxels))
        {
            if (FindFirstBlock(grid, b => grid.Palette.Item(b).Get<ConsoleComponent>() is not null) is not { } console)
                continue;
            if (FindFirstBlock(grid, b => grid.Palette.Item(b).Kind == "camera") is not { } camera)
                continue;

            var comp = grid.Palette.Item(console.Block).Get<ConsoleComponent>()!;
            var consoleInt3 = console.Cell.ToInt3();
            var camInt3 = camera.Cell.ToInt3();
            if (grid.Consoles.TryGet(consoleInt3)?.Camera != camInt3)
                grid.Consoles.ToggleCamera(consoleInt3, comp.Buttons, comp.GunsOnly, camInt3);
            GD.Print($"--bind-camera: bound camera at {camera.Cell} to console at {console.Cell} on {grid.Name}");
            return true;
        }
        GD.PushWarning("--bind-camera: no console and camera block on the same ship or world (try --demo-ship --launch --place-on-ship=53)");
        return false;
    }

    public bool AimAtShip(int itemId, bool place)
    {
        if (Grids.Ships.Count == 0)
        {
            GD.PushWarning("--preview-ship/--place-on-ship: there is no ship");
            return false;
        }
        if (Voxels.Palette.IndexOf(itemId) is not { } block)
        {
            GD.PushWarning($"--preview-ship/--place-on-ship: item {itemId} is not a placeable block in {Itemset.Header.Name}");
            return false;
        }
        if (!Player.Mode.TrySelectBlock(block))
        {
            Inventory.Add(itemId, 1);
            Player.Mode.TrySelectBlock(block);
        }
        var ship = Grids.Ships[^1];
        var eye = Player.GlobalPosition;
        var toShip = (ship.ToGlobal(ship.Mass.CenterOfMass.ToGodot()) - eye).Normalized();
        var side = toShip.Cross(Vector3.Up).Normalized();
        var up = side.Cross(toShip).Normalized();
        bool Fits(Aim aim) => Voxels.Palette.IsObject(block)
            ? Player.Mode.PlanObject(eye, aim) is { Placeable: true }
            : aim.Grid.ReservedProblem(aim.Before) is null && Grids.OverlapProblem(aim.Grid, [aim.Before]) is null &&
              !PlayerMotor.BodyOccupies(aim.Grid, eye, aim.Before);
        bool TouchesActivePower(Vector3I cell) => FaceSteps.Any(s =>
        {
            var t = ship.TargetAt(cell + s);
            return ship.Palette.IsPowered(ship.BlockOf(t)) && ship.Systems.IsBlockActive(t);
        });
        bool ClearCameraView(Vector3I cell) =>
            Voxels.Palette.Item(block).Kind != "camera" || !ship.IsSolid(cell + Vector3I.Forward);
        bool wantPower = place && ship.Palette.IsPowered(block);
        Aim? FindAim()
        {
            Aim? poweredFallback = null;
            Aim? fallback = null;
            for (int ring = 0; ring <= 16; ring++)
            for (int step = 0; step < (ring == 0 ? 1 : 18); step++)
            {
                float radius = Mathf.DegToRad(ring * 1.5f), angle = Mathf.DegToRad(step * 20f);
                var direction = (toShip + side * Mathf.Tan(radius) * Mathf.Cos(angle) + up * Mathf.Tan(radius) * Mathf.Sin(angle)).Normalized();
                if (!Grids.Raycast(eye, direction, 4 * VoxelWorld.Size, out var aim) || aim.Grid != ship || aim.Hit == aim.Before || !Fits(aim)) continue;
                bool powered = !wantPower || TouchesActivePower(aim.Before);
                if (powered && ClearCameraView(aim.Before)) return aim;
                if (powered) poweredFallback ??= aim;
                fallback ??= aim;
            }
            return poweredFallback ?? fallback;
        }
        if (FindAim() is not { } targetAim)
        {
            GD.PushWarning($"--preview-ship/--place-on-ship: no face of {ship.Name} in view where {Voxels.Palette.Item(block).Name} fits");
            return false;
        }
        Player.PinnedAim = targetAim;
        GD.Print($"aiming at {ship.Name} cell {targetAim.Hit} towards {targetAim.Before}");
        if (!place) return true;
        int before = ship.Revision;
        Player.PlaceAtAim();
        Player.PinnedAim = null;
        GD.Print(ship.Revision != before ? $"--place-on-ship: placed {Voxels.Palette.Item(block).Name} on {ship.Name} at {targetAim.Before}"
            : "--place-on-ship: nothing placed (see the HUD message)");
        return ship.Revision != before;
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
