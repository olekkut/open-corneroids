using Godot;
using OpenCorneroids.Content;
using OpenCorneroids.Content.Discovery;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Game.Audio;
using OpenCorneroids.Game.Content;
using OpenCorneroids.Game.Multiplayer;
using OpenCorneroids.Game.Persistence;
using OpenCorneroids.Game.Ui;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Multiplayer;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Game;

/// <summary>
/// Scans BYOA content, then switches between the menu and a world. Owns the save points that are not a key press:
/// leaving to the menu and closing the window both save the running world first.
/// </summary>
public partial class Main : Node
{
    sealed class PendingClientConnect : IDisposable
    {
        public ENetClientTransport? Transport;
        public ClientSession? Session;
        public WorldSyncClient? SyncClient;
        bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            SyncClient?.Dispose();
            SyncClient = null;
            if (Session is not null)
            {
                if (Session.State is ClientSessionState.Connecting or ClientSessionState.Handshaking or ClientSessionState.Connected)
                    Session.Disconnect("Connection aborted");
                Session.Dispose();
                Session = null;
            }
            if (Transport is not null)
            {
                Transport.Flush();
                Transport.Dispose();
                Transport = null;
            }
            Settings.GameSettings.Cvars.ServerRulesLocked = false;
        }
    }

    GameArgs _args = null!;
    TimedRunPolicy _timedPolicy;
    ContentLibrary _library = null!;
    IReadOnlyList<string> _roots = [];
    Node? _screen;
    WorldView? _loadingWorld;
    PendingClientConnect? _pendingClient;
    bool _hostStarted;
    readonly ScreenTransitionState _transitions = new();
    /// <summary>Parsed itemsets by entry, for matching a save's fingerprint; Def is null when the itemset does not parse.</summary>
    readonly Dictionary<ItemsetEntry, (ItemsetDef? Def, DiagnosticBag Diagnostics)> _parsed = new();

    public override void _Ready()
    {
        _args = GameArgs.Parse(OS.GetCmdlineUserArgs());
        _timedPolicy = TimedRunPolicy.From(_args.Frames, _args.Seconds, _args.ScreenshotPath, _args.QuitAfterSave, _args.RecordDir);
        GameInput.Register();
        Settings.GameSettings.Load();
        if (_args.PlayerName is { Length: > 0 } cliName)
            Settings.GameSettings.Cvars.SetString(Cvars.PlayerName, cliName);
        // Ours: procedural audio system lives on Main so UI clicks work in menus and world sounds pool across scenes.
        if (!_args.DedicatedServer)
            AddChild(new SoundSystem { Name = "SoundSystem" });
        // Closing the window must save first; _Notification accepts the quit once that is done.
        GetTree().AutoAcceptQuit = false;
        // The UI is laid out for 1280x720 and scaled to the window (project.godot, stretch mode canvas_items), so a
        // much smaller window would shrink the text past reading.
        DisplayServer.WindowSetMinSize(new Vector2I(960, 540));

        _roots = ByoaPaths.FindRoots(_args);
        _library = ContentLibrary.Scan(_roots);
        foreach (var d in _library.Diagnostics.AtLeast(Severity.Warning)) GD.PushWarning(d.ToString());
        GD.Print($"BYOA roots: {string.Join("; ", _roots)}; {_library.Packs.Count} packs, {_library.Itemsets.Count} itemsets");
        GD.Print($"Worlds folder: {WorldSaves.Folder}");

        RunCliStartup();
    }

    /// <summary>
    /// Closing the window saves first and quits only once that worked. A failed save (a file locked by a sync client or
    /// a virus scanner, a full disk) keeps the game open and asks, so an hour of building is not thrown away silently.
    /// </summary>
    public override void _Notification(int what)
    {
        if (what != NotificationWMCloseRequest) return;
        if (_screen is DedicatedServerRunner dedicated && GodotObject.IsInstanceValid(dedicated))
        {
            dedicated.SaveAndShutdown();
            _transitions.ConfirmClose();
            Quit();
            return;
        }
        switch (_transitions.RequestClose())
        {
            case CloseRequestAction.Ignore:
                return;
            case CloseRequestAction.QuitImmediately:
                Quit();
                return;
            case CloseRequestAction.SaveWorldThenQuit:
                if (_screen is WorldView world && GodotObject.IsInstanceValid(world))
                {
                    if (world.IsRemoteClient)
                    {
                        world.Network?.Shutdown("Window closed");
                        _transitions.ConfirmClose();
                        Quit();
                        return;
                    }
                    string? error;
                    try
                    {
                        error = world.Save();
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }
                    if (error is not null)
                    {
                        AskInWorld(world, "Could not save", $"{error}\n\nQuit anyway? Everything since the last successful save is lost.",
                            "Quit without saving", "Keep playing",
                            onOk: () =>
                            {
                                _transitions.ConfirmClose();
                                Quit();
                            },
                            onCancel: () => _transitions.CancelCloseConfirm());
                        return;
                    }
                }
                _transitions.ConfirmClose();
                Quit();
                return;
        }

        void Quit()
        {
            if (!IsAliveAndInTree()) return;
            GetTree().AutoAcceptQuit = true;
            GetTree().Quit();
        }
    }

    public override void _ExitTree()
    {
        _transitions.MarkExited();
        DisposePendingClient();
        NodeLifetime.FreeSafely(_loadingWorld);
        _loadingWorld = null;
        base._ExitTree();
    }

    void DisposePendingClient()
    {
        _pendingClient?.Dispose();
        _pendingClient = null;
    }

    public override void _Process(double delta) => TickTimedRun(delta);

    bool IsAliveAndInTree() => GodotObject.IsInstanceValid(this) && IsInsideTree();

    bool CanContinueLoad(int generation, LoadingScreen? loading = null) =>
        IsAliveAndInTree() && _transitions.IsLoadActive(generation) && (loading is null || GodotObject.IsInstanceValid(loading));

    void DiscardLoadingWorld(WorldView? world)
    {
        if (world is not null && ReferenceEquals(_loadingWorld, world)) _loadingWorld = null;
        NodeLifetime.FreeSafely(world);
    }

    void StartGuardedLoad(Func<int, Task> work)
    {
        if (!_transitions.TryBeginLoad(out int generation)) return;
        _ = RunGuardedLoadAsync(generation, work);
    }

    async Task RunGuardedLoadAsync(int generation, Func<int, Task> work)
    {
        try
        {
            await work(generation);
        }
        catch (Exception ex)
        {
            GD.PushError($"World load failed: {ex}");
            DisposePendingClient();
            var pending = _loadingWorld;
            _loadingWorld = null;
            NodeLifetime.FreeSafely(pending);
            if (IsAliveAndInTree() && _transitions.EndLoadToMenu(generation))
                ShowMenu($"Could not load world: {ex.Message}");
        }
    }

    async Task<WorldView?> StartNewWorldAsync(NewWorldSettings settings, int generation, bool saveWhenReady = false, int? hostPort = null)
    {
        var loading = new LoadingScreen();
        loading.Setup(settings.Name);
        Swap(loading);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!CanContinueLoad(generation, loading)) return null;

        await loading.SetStep("Loading itemset & texture packs...", 0.15);
        if (!CanContinueLoad(generation, loading)) return null;

        var info = new WorldInfo(settings.Name, settings.Seed, settings.Creative, settings.TexturePacks.Select(p => p.Id).ToList(),
            WorldSaves.PathFor(settings.Name));

        var loaded = await Task.Run(() => _library.Load(settings.Itemset, settings.TexturePacks));
        if (!CanContinueLoad(generation, loading)) return null;
        foreach (var d in loaded.Diagnostics.AtLeast(Severity.Warning)) GD.PushWarning(d.ToString());
        if (loaded.Itemset is null || loaded.BlockAtlas is null)
        {
            if (_transitions.EndLoadToMenu(generation))
                ShowMenu($"Could not load {settings.Itemset.Header.Name}: " +
                         string.Join("; ", loaded.Diagnostics.AtLeast(Severity.Error).Take(3)));
            return null;
        }

        await loading.SetStep("Initializing voxel world...", 0.35, completedNotice: "Itemset & textures loaded");
        if (!CanContinueLoad(generation, loading)) return null;

        var world = new WorldView { Mapping = _args.TextureMapping };
        _loadingWorld = world;
        WireWorldSignals(world);

        bool ok = await world.SetupAsync(loaded, info, saved: null, async (step, frac, detail, completed) =>
        {
            if (!CanContinueLoad(generation, loading)) return;
            await loading.SetStep(step, frac, detail, completed);
        });

        if (!CanContinueLoad(generation, loading))
        {
            DiscardLoadingWorld(world);
            return null;
        }

        if (!ok)
        {
            DiscardLoadingWorld(world);
            if (_transitions.EndLoadToMenu(generation))
                ShowMenu($"{settings.Itemset.Header.Name} has no placeable single-cell blocks with textures.");
            return null;
        }

        await loading.SetStep("Finalizing world...", 0.98, completedNotice: "Asteroids generated");
        if (!CanContinueLoad(generation, loading) || !GodotObject.IsInstanceValid(world))
        {
            DiscardLoadingWorld(world);
            return null;
        }

        // Into the scene first, as a loaded world is: the hooks move and turn the player, which needs the tree.
        _loadingWorld = null;
        if (!_transitions.CompleteLoadToWorld(generation))
        {
            NodeLifetime.FreeSafely(world);
            return null;
        }
        Swap(world);
        ApplyNewWorldHooks(world);
        StartHostIfRequested(world, hostPort);
        if (saveWhenReady) world.Save();
        return world;
    }

    WorldView? StartNewWorld(NewWorldSettings settings)
    {
        var info = new WorldInfo(settings.Name, settings.Seed, settings.Creative, settings.TexturePacks.Select(p => p.Id).ToList(),
            WorldSaves.PathFor(settings.Name));
        var world = StartWorld(settings.Itemset, settings.TexturePacks, info, saved: null);
        if (world is null) return null;
        ApplyNewWorldHooks(world);
        return world;
    }

    WorldView? StartWorld(ItemsetEntry entry, IReadOnlyList<PackInfo> texturePacks, WorldInfo info, WorldSnapshot? saved)
    {
        var loaded = _library.Load(entry, texturePacks);
        foreach (var d in loaded.Diagnostics.AtLeast(Severity.Warning)) GD.PushWarning(d.ToString());
        if (loaded.Itemset is null || loaded.BlockAtlas is null)
        {
            ShowMenu($"Could not load {entry.Header.Name}: " +
                     string.Join("; ", loaded.Diagnostics.AtLeast(Severity.Error).Take(3)));
            return null;
        }

        var world = new WorldView { Mapping = _args.TextureMapping };
        WireWorldSignals(world);
        Swap(world);
        if (!world.Setup(loaded, info, saved))
        {
            ShowMenu($"{entry.Header.Name} has no placeable single-cell blocks with textures.");
            return null;
        }
        _transitions.EnterWorldDirectly();
        return world;
    }

    /// <summary>Save and exit (the Game menu): save, then the menu. If saving fails the world stays until the player decides.</summary>
    async Task LeaveWorldAsync(WorldView world)
    {
        if (!IsAliveAndInTree() || !GodotObject.IsInstanceValid(world) || _screen != world) return;
        if (!_transitions.TryBeginLeave()) return;

        if (world.IsRemoteClient)
        {
            world.Network?.Shutdown("Left multiplayer server");
            _transitions.CompleteLeaveToMenu();
            ShowMenu(null);
            return;
        }

        try
        {
            world.Player.InputLocked = true;
            world.Flash("Saving world...", warning: false, seconds: 5);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            if (!IsAliveAndInTree() || !GodotObject.IsInstanceValid(world) || _screen != world || _transitions.Phase != ScreenPhase.Leaving)
            {
                _transitions.CompleteLeaveToMenu();
                return;
            }

            string? error = null;
            try
            {
                error = world.Save();
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            if (error is null)
            {
                _transitions.CompleteLeaveToMenu();
                ShowMenu(null);
                return;
            }

            world.Player.InputLocked = false;
            AskInWorld(world, "Could not save", $"{error}\n\nLeave to the menu anyway? Everything since the last successful save is lost.",
                "Leave without saving", "Keep playing",
                onOk: () =>
                {
                    if (!IsAliveAndInTree()) return;
                    _transitions.CompleteLeaveToMenu();
                    ShowMenu($"'{world.Info.Name}' was not saved: {error}");
                },
                onCancel: () => _transitions.FailLeaveBackToWorld());
        }
        catch (Exception ex)
        {
            GD.PushError($"Failed while leaving world: {ex}");
            if (IsAliveAndInTree() && GodotObject.IsInstanceValid(world) && _screen == world)
            {
                world.Player.InputLocked = false;
                _transitions.FailLeaveBackToWorld();
            }
            else
            {
                _transitions.CompleteLeaveToMenu();
            }
        }
    }

    /// <summary>
    /// A question over the running world, which is paused meanwhile (no input, no physics, no F5). Cancel resumes it;
    /// the mouse is released so the dialog can be clicked.
    /// </summary>
    void AskInWorld(WorldView world, string title, string text, string okText, string cancelText, Action onOk, Action? onCancel = null)
    {
        if (!IsAliveAndInTree() || !IsInstanceValid(world)) return;
        world.ProcessMode = ProcessModeEnum.Disabled;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        Dialogs.Show(this, title, text, onOk, okText, cancelText, () =>
        {
            if (IsInstanceValid(world))
            {
                world.ProcessMode = ProcessModeEnum.Inherit;
                // The F3 frame timer would otherwise count the whole pause as one frame.
                PerfMonitor.Timers.SkipFrame();
            }
            onCancel?.Invoke();
        });
    }

    // ---- loading ----

    async Task<WorldView?> LoadWorldAsync(string path, int generation, int? hostPort = null)
    {
        var loading = new LoadingScreen();
        loading.Setup(Path.GetFileNameWithoutExtension(path));
        Swap(loading);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!CanContinueLoad(generation, loading)) return null;

        await loading.SetStep("Reading world save...", 0.10);
        if (!CanContinueLoad(generation, loading)) return null;

        WorldSnapshot saved;
        try
        {
            saved = await Task.Run(() => WorldStore.Load(path));
        }
        catch (Exception e) when (e is WorldSaveException or IOException or UnauthorizedAccessException)
        {
            if (!CanContinueLoad(generation, loading)) return null;
            if (_transitions.EndLoadToMenu(generation))
                ShowMenu($"Could not load {Path.GetFileName(path)}: {e.Message}");
            return null;
        }
        if (!CanContinueLoad(generation, loading)) return null;

        await loading.SetStep("Resolving itemset compatibility...", 0.20, completedNotice: $"World save loaded: {saved.Name}");
        if (!CanContinueLoad(generation, loading)) return null;

        var match = ResolveItemset(saved);
        if (match.Entry is not { } entry || match.Check.Status == BindingStatus.DifferentItemset)
        {
            if (_transitions.EndLoadToMenu(generation))
                ShowMenu(match.Check.Message);
            return null;
        }
        var check = match.Check;

        if (AskBeforeLoading(saved, entry, match) is not { } ask)
            return await OpenSavedAsync(saved, path, entry, check, acceptedCells: 0, acceptedItems: 0, loading, generation, hostPort);
        if (!_transitions.EndLoadToMenu(generation)) return null;
        var menu = ShowMenu(null);
        menu.Confirm(ask.Title, ask.Text,
            () => StartGuardedLoad(nextGen => OpenSavedAsync(saved, path, entry, check, ask.Cells, ask.Items, null, nextGen, hostPort)), okText: "Load anyway");
        return null;
    }

    /// <summary>
    /// Reads a save and finds the itemset it needs. An exact fingerprint match loads silently; the same itemset from
    /// the same pack with edited content loads with a warning, or after a confirmation when blocks the world uses are
    /// gone or the player's items no longer match; a same-key itemset from another pack always asks first; anything
    /// else is refused with the name of the itemset to install (see <see cref="AskBeforeLoading"/>). Never throws for
    /// a bad file.
    /// </summary>
    WorldView? LoadWorld(string path)
    {
        WorldSnapshot saved;
        try
        {
            saved = WorldStore.Load(path);
        }
        catch (Exception e) when (e is WorldSaveException or IOException or UnauthorizedAccessException)
        {
            ShowMenu($"Could not load {Path.GetFileName(path)}: {e.Message}");
            return null;
        }

        var match = ResolveItemset(saved);
        if (match.Entry is not { } entry || match.Check.Status == BindingStatus.DifferentItemset)
        {
            ShowMenu(match.Check.Message);
            return null;
        }
        var check = match.Check;

        if (AskBeforeLoading(saved, entry, match) is not { } ask)
            return OpenSaved(saved, path, entry, check, acceptedCells: 0, acceptedItems: 0);
        var menu = _screen as MainMenu ?? ShowMenu(null);
        menu.Confirm(ask.Title, ask.Text, () => OpenSaved(saved, path, entry, check, ask.Cells, ask.Items), okText: "Load anyway");
        return null;
    }

    /// <summary>A question to ask before loading a save, and the losses the player accepts by answering yes.</summary>
    /// <param name="Cells">Placed blocks that will become empty space.</param>
    /// <param name="Items">Inventory and suit items that will find no room.</param>
    sealed record LoadQuestion(string Title, string Text, int Cells, long Items);

    /// <summary>
    /// Whether loading needs a yes first, and the question: always for a same-key itemset from another pack, when blocks
    /// the world uses are gone, and when the player's items no longer match (<see cref="BindingResult.AsksAboutItems"/>),
    /// with the real counts. Null loads straight away.
    /// </summary>
    static LoadQuestion? AskBeforeLoading(WorldSnapshot saved, ItemsetEntry entry, ItemsetMatch match)
    {
        var check = match.Check;
        if (!match.OtherPack && check.Status != BindingStatus.Incompatible && !check.AsksAboutItems) return null;

        int cells = 0;
        var question = new List<string>();
        if (match.OtherPack)
        {
            question.Add($"'{saved.Name}' was made with {saved.Itemset.Name} from '{saved.Itemset.PackId}', which is not installed. " +
                         $"{entry.Header.Name} from '{entry.Pack.Id}' uses the same itemset key ({entry.Header.Key}) but is another " +
                         "pack: blocks and items keep their ids, but may behave differently or be different things.");
        }
        else if (check.Status != BindingStatus.Exact)
            question.Add($"'{saved.Name}' was saved with a different version of {saved.Itemset.Name} from '{saved.Itemset.PackId}'.");
        if (check.Status == BindingStatus.Incompatible)
        {
            var missing = check.MissingBlockIds.ToHashSet();
            cells = saved.Cells.Count(c => c != WorldSnapshot.Air && missing.Contains(saved.Palette[c])) +
                    saved.Objects.Count(o => missing.Contains(o.BlockId)) +
                    saved.Ships.Sum(ship => ship.Cells.Count(c => c != WorldSnapshot.Air && missing.Contains(ship.Palette[c])) +
                                            ship.Objects.Count(o => missing.Contains(o.BlockId)));
            question.Add($"{check.MissingBlockIds.Count} block type(s) the world uses do not exist in {entry.Header.Name} from " +
                         $"'{entry.Pack.Id}' (blockIds {string.Join(", ", check.MissingBlockIds)}). At least {cells} placed block(s) " +
                         "of those types will become empty space.");
        }
        long items = 0;
        if (check.AsksAboutItems && check.ItemProblems.Describe(entry.Header.Name) is { } itemNotes)
        {
            question.Add("Inventory and suit: " + itemNotes);
            items = check.ItemProblems.LostItems;
        }
        else if (match.OtherPack && saved.Inventory.Any(s => s is not null))
            question.Add("Inventory items are matched by item id, so some may now be different items.");

        bool rebinds = match.OtherPack || check.Status != BindingStatus.Exact;
        question.Add(rebinds ? "The world is bound to this itemset from its next save on. Load anyway?" : "Load anyway?");
        var title = match.OtherPack ? "Different pack"
            : check.Status == BindingStatus.Exact ? "Items can't all be restored"
            : "Itemset changed";
        return new LoadQuestion(title, string.Join("\n\n", question), cells, items);
    }

    List<PackInfo> ResolveSavedTexturePacks(WorldSnapshot saved)
    {
        var packs = new List<PackInfo>();
        foreach (var id in saved.TexturePacks)
        {
            if (_library.FindPack(id) is { } pack) packs.Add(pack);
            else GD.PushWarning($"World '{saved.Name}' uses texture pack '{id}', which is not installed; loading without it");
        }
        return packs;
    }

    static string SavePathFor(string path) =>
        path.EndsWith(".wrl", StringComparison.OrdinalIgnoreCase)
            ? Path.ChangeExtension(path, WorldStore.Extension)
            : path;

    void FinalizeOpenedSavedWorld(WorldView world, WorldSnapshot saved, string path, BindingResult check, int resolvedPackCount, int acceptedCells, long acceptedItems, int? hostPort = null)
    {
        GD.Print($"Loaded world '{saved.Name}' from {path} ({check.Status}): {check.Message}");

        var notes = new List<string>();
        if (check.Status != BindingStatus.Exact) notes.Add(check.Message);
        notes.AddRange(world.LoadNotes);
        if (resolvedPackCount < saved.TexturePacks.Count) notes.Add("Some of this world's texture packs are not installed.");
        if (notes.Count > 0)
        {
            var text = string.Join("  ", notes);
            GD.PushWarning(text);
            world.Flash(text, warning: true, seconds: 10);
        }
        ApplyHooks(world);
        StartHostIfRequested(world, hostPort);

        GuardLosses(world, saved, acceptedCells, acceptedItems);
    }

    async Task<WorldView?> OpenSavedAsync(WorldSnapshot saved, string path, ItemsetEntry entry, BindingResult check, int acceptedCells, long acceptedItems, LoadingScreen? loading, int generation, int? hostPort = null)
    {
        if (loading is null)
        {
            loading = new LoadingScreen();
            loading.Setup(saved.Name);
            Swap(loading);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!CanContinueLoad(generation, loading)) return null;
        }

        await loading.SetStep("Finding texture packs...", 0.25, completedNotice: $"Itemset '{entry.Header.Name}' matched");
        if (!CanContinueLoad(generation, loading)) return null;

        var packs = ResolveSavedTexturePacks(saved);
        var info = new WorldInfo(saved.Name, saved.Seed, saved.Creative, saved.TexturePacks, SavePathFor(path));

        await loading.SetStep("Loading textures and content...", 0.32);
        if (!CanContinueLoad(generation, loading)) return null;

        var loaded = await Task.Run(() => _library.Load(entry, packs));
        if (!CanContinueLoad(generation, loading)) return null;
        foreach (var d in loaded.Diagnostics.AtLeast(Severity.Warning)) GD.PushWarning(d.ToString());
        if (loaded.Itemset is null || loaded.BlockAtlas is null)
        {
            if (_transitions.EndLoadToMenu(generation))
                ShowMenu($"Could not load {entry.Header.Name}: " +
                         string.Join("; ", loaded.Diagnostics.AtLeast(Severity.Error).Take(3)));
            return null;
        }

        await loading.SetStep("Creating world...", 0.38, completedNotice: "Textures & materials loaded");
        if (!CanContinueLoad(generation, loading)) return null;

        var world = new WorldView { Mapping = _args.TextureMapping };
        _loadingWorld = world;
        WireWorldSignals(world);

        bool ok = await world.SetupAsync(loaded, info, saved, async (step, frac, detail, completed) =>
        {
            if (!CanContinueLoad(generation, loading)) return;
            await loading.SetStep(step, frac, detail, completed);
        });

        if (!CanContinueLoad(generation, loading))
        {
            DiscardLoadingWorld(world);
            return null;
        }

        if (!ok)
        {
            DiscardLoadingWorld(world);
            if (_transitions.EndLoadToMenu(generation))
                ShowMenu($"{entry.Header.Name} has no placeable single-cell blocks with textures.");
            return null;
        }

        await loading.SetStep("Entering world...", 0.98, completedNotice: "World rebuilt");
        if (!CanContinueLoad(generation, loading) || !GodotObject.IsInstanceValid(world))
        {
            DiscardLoadingWorld(world);
            return null;
        }

        _loadingWorld = null;
        if (!_transitions.CompleteLoadToWorld(generation))
        {
            NodeLifetime.FreeSafely(world);
            return null;
        }
        Swap(world);
        FinalizeOpenedSavedWorld(world, saved, path, check, packs.Count, acceptedCells, acceptedItems, hostPort);
        return world;
    }

    /// <param name="acceptedCells">Lost cells the player already agreed to; any loss beyond it asks again.</param>
    /// <param name="acceptedItems">Lost items the player already agreed to; likewise.</param>
    WorldView? OpenSaved(WorldSnapshot saved, string path, ItemsetEntry entry, BindingResult check, int acceptedCells, long acceptedItems)
    {
        var packs = ResolveSavedTexturePacks(saved);
        var info = new WorldInfo(saved.Name, saved.Seed, saved.Creative, saved.TexturePacks, SavePathFor(path));
        var world = StartWorld(entry, packs, info, saved);
        if (world is null) return null;
        FinalizeOpenedSavedWorld(world, saved, path, check, packs.Count, acceptedCells, acceptedItems);
        return world;
    }

    /// <summary>
    /// Holds saves and asks when a load lost more than the player already agreed to: placed blocks (the palette also
    /// drops blocks without a usable texture, e.g. a texture pack that supplied it is gone, and a bigger save loses what
    /// lies outside this world; none of that shows in the binding check) or inventory and suit items that found no room.
    /// It is asked before anything can save over the file that still has them.
    /// </summary>
    void GuardLosses(WorldView world, WorldSnapshot saved, int acceptedCells, long acceptedItems)
    {
        bool cells = world.LostCells > acceptedCells, items = world.LostItems > acceptedItems;
        if (!cells && !items) return;
        var lost = new List<string>();
        if (cells)
        {
            GD.PushWarning($"{world.LostCells} placed block(s) of '{saved.Name}' could not be restored");
            lost.Add($"{world.LostCells} placed block(s) of '{saved.Name}' could not be restored and are empty space now: this itemset " +
                     "and its textures can't show their block type, or they lie outside the world.");
        }
        if (items)
        {
            GD.PushWarning($"{world.LostItems} item(s) of '{saved.Name}' could not be restored");
            lost.Add($"{world.LostItems} item(s) of the inventory and suit of '{saved.Name}' found no room in the inventory and are gone now.");
        }
        world.HoldSaves = true;
        var title = !items ? "Blocks could not be restored" : !cells ? "Items could not be restored" : "Blocks and items could not be restored";
        AskInWorld(world, title,
            string.Join("\n\n", lost) + "\n\n" +
            "The save file still has them. Keep playing, and the next save (F5, leaving or closing) drops them for good; " +
            "or go back to the menu without saving and restore the missing content first.",
            "Back to menu", "Keep playing",
            onOk: () => ShowMenu($"'{saved.Name}' was not changed."),
            onCancel: () => world.HoldSaves = false);
    }

    /// <summary>What <see cref="ResolveItemset"/> found.</summary>
    /// <param name="OtherPack">The itemset comes from a pack other than the one the world was saved with.</param>
    readonly record struct ItemsetMatch(ItemsetEntry? Entry, BindingResult Check, bool OtherPack);

    /// <summary>
    /// The installed itemset that best fits a save: one with the saved fingerprint if any (the saved pack first). Else,
    /// when the saved pack is installed, its own same-key itemset, even if blocks are missing: another pack that happens
    /// to define those blocks is not what the world was built with. Only without the saved pack does another same-key
    /// pack stand in (best check first), and that is flagged so loading asks.
    /// </summary>
    ItemsetMatch ResolveItemset(WorldSnapshot saved)
    {
        var binding = saved.Itemset;
        bool IsSavedPack(ItemsetEntry e) => e.Pack.Id.Equals(binding.PackId, StringComparison.OrdinalIgnoreCase);
        var sameKey = _library.Itemsets.Where(e => e.Header.Key.Equals(binding.Key, StringComparison.Ordinal)).ToList();
        var candidates = sameKey
            .OrderByDescending(IsSavedPack)
            .Select(e => (Entry: e, Def: Parse(e)))
            .Where(c => c.Def is not null)
            // The same inventory size and fill order the load will use (WorldView), so the prompt and the load agree.
            .Select(c => (c.Entry, Check: SaveBinding.Check(saved, c.Def!, c.Entry.Pack.Id, InventorySize.SlotCountFor(saved),
                InventorySize.FillOrderFor(saved))))
            .ToList();

        foreach (var c in candidates)
            if (c.Check.Status == BindingStatus.Exact) return new(c.Entry, c.Check, false);

        var own = candidates.Where(c => IsSavedPack(c.Entry)).ToList();
        var pool = own.Count > 0 ? own : candidates;
        if (pool.Count > 0)
        {
            var best = pool.MinBy(c => ((int)c.Check.Status, c.Check.MissingBlockIds.Count, c.Check.ItemProblems.LostItems));
            return new(best.Entry, best.Check, own.Count == 0);
        }

        // Nothing usable. Say whether the itemset is missing or present but broken: a pack whose itemset file no longer
        // parses (a hand edit gone wrong) is in the folder, and "put the pack back" would send the player looking for it.
        string message;
        if ((sameKey.FirstOrDefault(IsSavedPack) ?? sameKey.FirstOrDefault()) is { } broken)
            message = $"'{saved.Name}' needs the itemset '{binding.Name}' ({binding.Key}). '{broken.Header.Name}' from '{broken.Pack.Id}' " +
                      $"is installed, but its itemset file could not be read: {ParseError(broken)}";
        else
            message = $"'{saved.Name}' needs the itemset '{binding.Name}' ({binding.Key}) from '{binding.PackId}', which is not installed. " +
                      "Put that pack back in a BYOA folder and restart to play this world.";
        return new(null, new BindingResult(BindingStatus.DifferentItemset, [], message), false);
    }

    /// <summary>Parsing alone gives the fingerprint; atlases are only loaded for the itemset actually played.</summary>
    ItemsetDef? Parse(ItemsetEntry entry)
    {
        if (!_parsed.TryGetValue(entry, out var parsed))
        {
            var diagnostics = new DiagnosticBag();
            _parsed[entry] = parsed = (ItemsetParser.Parse(entry.Pack.Source, entry.Path, diagnostics), diagnostics);
        }
        return parsed.Def;
    }

    /// <summary>Why <see cref="Parse"/> returned null for this entry, for the player.</summary>
    string ParseError(ItemsetEntry entry)
    {
        Parse(entry);
        return _parsed[entry].Diagnostics.AtLeast(Severity.Error).FirstOrDefault()?.ToString() ?? "unknown error";
    }

    // ---- screens ----

    /// <param name="error">Shown as the menu's banner and also logged, so a failed load or save is in the log
    /// (and the console) and not only on screen.</param>
    MainMenu ShowMenu(string? error)
    {
        _transitions.EnterMenuDirectly();
        if (error is not null) GD.PushWarning(error);
        Input.MouseMode = Input.MouseModeEnum.Visible;
        var menu = new MainMenu();
        menu.NewWorldRequested += settings => StartGuardedLoad(gen => StartNewWorldAsync(settings, gen));
        menu.LoadRequested += path => StartGuardedLoad(gen => LoadWorldAsync(path, gen));
        menu.JoinRequested += (host, port) => StartGuardedLoad(gen => ConnectToServerAsync(host, port, gen));
        menu.HostLoadRequested += (path, port) => StartGuardedLoad(gen => LoadWorldAsync(path, gen, hostPort: port));
        menu.HostNewWorldRequested += (settings, port) => StartGuardedLoad(gen => StartNewWorldAsync(settings, gen, hostPort: port));
        Swap(menu);
        menu.Setup(_library, _roots, error);
        return menu;
    }

    void WireWorldSignals(WorldView world)
    {
        world.ExitRequested += () => _ = LeaveWorldAsync(world);
        world.ConnectRequested += (host, port) => StartGuardedLoad(gen => ConnectToServerAsync(host, port, gen));
    }

    void StartHostIfRequested(WorldView world, int? explicitHostPort)
    {
        if (world.IsRemoteClient || world.Network?.IsHost == true) return;
        if (explicitHostPort is { } menuPort)
        {
            if (!world.StartMultiplayerHost(menuPort, out var hostError))
                world.Flash($"Could not host on UDP port {menuPort}: {hostError}", warning: true, seconds: 8);
            return;
        }
        MaybeStartHost(world);
    }

    void MaybeStartHost(WorldView world)
    {
        if (!_args.Host || _hostStarted || world.IsRemoteClient || world.Network?.IsHost == true) return;
        _hostStarted = true;
        int port = _args.HostPort ?? Settings.GameSettings.Cvars.Int(Cvars.Port);
        if (!world.StartMultiplayerHost(port, out var hostError))
            world.Flash($"Could not host on UDP port {port}: {hostError}", warning: true, seconds: 8);
    }

    /// <summary>
    /// Ours: connects to a remote multiplayer server, downloads its chunked <see cref="WorldSnapshot"/>, opens
    /// <see cref="WorldView"/> in client mode, and runs any pending CLI hooks.
    /// </summary>
    async Task<WorldView?> ConnectToServerAsync(string host, int port, int generation)
    {
        string endpoint = NetEndpointParser.Format(host, port);
        var loading = new LoadingScreen();
        loading.Setup($"Joining {endpoint}");
        Swap(loading);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!CanContinueLoad(generation, loading)) return null;

        await loading.SetStep("Loading itemset & textures...", 0.15);
        if (!CanContinueLoad(generation, loading)) return null;

        string itemsetChoice = _args.Itemset ?? "auto";
        if (PickItemset(itemsetChoice, out var itemsetProblem) is not { } entry)
        {
            FailClientConnect(generation, endpoint, itemsetProblem ?? $"Could not find itemset '{itemsetChoice}'.");
            return null;
        }

        var packs = _args.TexturePacks.Select(_library.FindPack).OfType<PackInfo>().ToList();
        var loaded = await Task.Run(() => _library.Load(entry, packs));
        if (!CanContinueLoad(generation, loading)) return null;
        foreach (var d in loaded.Diagnostics.AtLeast(Severity.Warning)) GD.PushWarning(d.ToString());
        if (loaded.Itemset is null || loaded.BlockAtlas is null)
        {
            FailClientConnect(generation, endpoint,
                $"Could not load {entry.Header.Name}: " + string.Join("; ", loaded.Diagnostics.AtLeast(Severity.Error).Take(3)));
            return null;
        }

        await loading.SetStep($"Connecting to {endpoint}...", 0.30, completedNotice: "Itemset loaded");
        if (!CanContinueLoad(generation, loading)) return null;

        DisposePendingClient();
        string playerName = _args.PlayerName ?? Settings.GameSettings.Cvars.GetString(Cvars.PlayerName);
        string itemsetHash = NetItemsetHash.Compute(loaded.Itemset);

        var pending = new PendingClientConnect();
        _pendingClient = pending;

        WorldSnapshot? receivedSnapshot = null;
        string? failedReason = null;
        bool loggedJoined = false;

        Action<ServerWelcomeMessage> onJoined = welcome =>
        {
            loggedJoined = true;
            GD.Print($"[client] Connected to {endpoint} as '{welcome.AssignedName}' (#{welcome.AssignedPlayerId})");
        };
        Action<RejectReason, string> onRejected = (reason, detail) =>
        {
            failedReason = string.IsNullOrWhiteSpace(detail) ? $"Rejected ({reason})" : detail;
        };
        Action<string> onKicked = reason =>
        {
            failedReason = $"Kicked: {reason}";
        };
        Action<string> onDisconnected = reason =>
        {
            failedReason ??= string.IsNullOrWhiteSpace(reason) ? "Disconnected from server" : reason;
        };
        Action<WorldSnapshot> onSnapshot = snap =>
        {
            receivedSnapshot = snap;
        };

        try
        {
            pending.Transport = new ENetClientTransport();
            pending.Session = new ClientSession(pending.Transport, itemsetHash, playerName);
            pending.SyncClient = new WorldSyncClient(pending.Session, Settings.GameSettings.Cvars);

            pending.Session.Joined += onJoined;
            pending.Session.Rejected += onRejected;
            pending.Session.Kicked += onKicked;
            pending.Session.Disconnected += onDisconnected;
            pending.SyncClient.SnapshotReceived += onSnapshot;

            pending.Session.Connect(host, port);
        }
        catch (Exception ex)
        {
            DisposePendingClient();
            FailClientConnect(generation, endpoint, ex.Message);
            return null;
        }

        ulong lastTickMsec = Time.GetTicksMsec();
        double snapshotWaitElapsed = 0.0;
        const double SnapshotWaitTimeoutSeconds = 20.0;

        try
        {
            while (receivedSnapshot is null && failedReason is null)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!CanContinueLoad(generation, loading) || !ReferenceEquals(_pendingClient, pending))
                {
                    DisposePendingClient();
                    return null;
                }

                ulong nowMsec = Time.GetTicksMsec();
                double dt = Math.Clamp((nowMsec - lastTickMsec) / 1000.0, 0.0, ShipPhysics.MaxFrame);
                lastTickMsec = nowMsec;

                pending.Session.Poll();
                pending.Session.Tick(dt);

                if (loggedJoined)
                {
                    snapshotWaitElapsed += dt;
                    if (snapshotWaitElapsed >= SnapshotWaitTimeoutSeconds)
                    {
                        failedReason = "Timed out waiting for world snapshot from server.";
                        break;
                    }
                }
            }
        }
        finally
        {
            if (pending.Session is not null)
            {
                pending.Session.Joined -= onJoined;
                pending.Session.Rejected -= onRejected;
                pending.Session.Kicked -= onKicked;
                pending.Session.Disconnected -= onDisconnected;
            }
            if (pending.SyncClient is not null)
                pending.SyncClient.SnapshotReceived -= onSnapshot;
        }

        if (receivedSnapshot is null)
        {
            string reason = failedReason ?? "Disconnected before world snapshot arrived.";
            DisposePendingClient();
            FailClientConnect(generation, endpoint, reason);
            return null;
        }

        GD.Print(FormattableString.Invariant(
            $"[client] World snapshot received ('{receivedSnapshot.Name}', {receivedSnapshot.Ships.Count} ships)"));

        await loading.SetStep("Rebuilding synced world...", 0.55, completedNotice: "World snapshot received");
        if (!CanContinueLoad(generation, loading) || !ReferenceEquals(_pendingClient, pending))
        {
            DisposePendingClient();
            return null;
        }

        var info = new WorldInfo(
            receivedSnapshot.Name,
            receivedSnapshot.Seed,
            receivedSnapshot.Creative,
            receivedSnapshot.TexturePacks,
            FilePath: string.Empty);

        var world = new WorldView { Mapping = _args.TextureMapping };
        _loadingWorld = world;
        WireWorldSignals(world);

        bool ok = await world.SetupAsync(
            loaded,
            info,
            saved: receivedSnapshot,
            onProgress: async (step, frac, detail, completed) =>
            {
                pending.Session?.Poll();
                if (!CanContinueLoad(generation, loading)) return;
                await loading.SetStep(step, frac, detail, completed);
            },
            isRemoteClient: true);

        if (!CanContinueLoad(generation, loading) || !ReferenceEquals(_pendingClient, pending))
        {
            DiscardLoadingWorld(world);
            DisposePendingClient();
            return null;
        }

        if (!ok)
        {
            DiscardLoadingWorld(world);
            DisposePendingClient();
            FailClientConnect(generation, endpoint, $"{entry.Header.Name} has no placeable single-cell blocks with textures.");
            return null;
        }

        // Transfer ownership of the live transport/session/sync client into WorldView.
        var transport = pending.Transport!;
        var session = pending.Session!;
        var syncClient = pending.SyncClient!;
        pending.Transport = null;
        pending.Session = null;
        pending.SyncClient = null;
        _pendingClient = null;

        _loadingWorld = null;
        if (!_transitions.CompleteLoadToWorld(generation))
        {
            syncClient.Dispose();
            session.Dispose();
            transport.Dispose();
            NodeLifetime.FreeSafely(world);
            return null;
        }

        Swap(world);
        world.AttachMultiplayerClient(transport, session, syncClient, endpoint);
        ApplyNewWorldHooks(world);
        return world;
    }

    void FailClientConnect(int generation, string endpoint, string reason)
    {
        GD.PushWarning($"[client] Connection to {endpoint} failed: {reason}");
        if (_timedPolicy.ShouldTick && _args.ConnectHost is not null)
        {
            GetTree().Quit(1);
            return;
        }
        if (IsAliveAndInTree() && _transitions.EndLoadToMenu(generation))
            ShowMenu($"Could not connect to {endpoint}: {reason}");
    }

    void Swap(Node screen)
    {
        NodeLifetime.FreeSafely(_screen);
        _screen = screen;
        ResetTimedCounters();
        AddChild(screen);
    }
}
