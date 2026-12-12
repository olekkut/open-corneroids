using Godot;
using OpenCorneroids.Content;
using OpenCorneroids.Content.Discovery;
using OpenCorneroids.Game.Multiplayer;
using OpenCorneroids.Game.Persistence;
using OpenCorneroids.Game.Player;
using OpenCorneroids.Game.Ui;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Game;

public partial class Main
{
    int _worldFrames;
    /// <summary>Game time since the screen started, each frame counted up to <see cref="ShipPhysics.MaxFrame"/>.</summary>
    double _worldSeconds;
    /// <summary>The timed screenshot or save is done; quitting may take another frame, which must not do it again.</summary>
    bool _timedDone;
    bool _hooksApplied;
    ulong _measureStartMs;
    double _nextRecord = 0.3;
    int _recorded;

    void ResetTimedCounters()
    {
        _worldFrames = 0;
        _worldSeconds = 0;
    }

    void RunCliStartup()
    {
        if (_args.DedicatedServer)
        {
            var dedicated = new DedicatedServerRunner { Name = "DedicatedServer" };
            Swap(dedicated);
            if (!dedicated.Start(_library, _args))
                GetTree().Quit(1);
            return;
        }

        if (_args.ConnectHost is { } connectHost)
        {
            StartGuardedLoad(gen => ConnectToServerAsync(connectHost, _args.ConnectPort, gen));
            return;
        }

        var savePlan = CliArgRules.PlanStartupSave(_args.NewWorld is not null, _timedPolicy);
        WorldView? world = null;
        if (_args.Load is { } name)
        {
            if (WorldSaves.FindFile(name) is { } file)
            {
                if (savePlan.ImmediateSaveAndQuit) world = LoadWorld(file);
                else StartGuardedLoad(gen => LoadWorldAsync(file, gen));
            }
            else ShowMenu($"There is no saved world called '{name}'.");
        }
        else if ((_args.Itemset ?? (_args.NewWorld is not null ? "auto" : null)) is { } choice)
        {
            if (PickItemset(choice, out var problem) is { } entry)
            {
                var packs = _args.TexturePacks.Select(_library.FindPack).OfType<PackInfo>().ToList();
                var worldName = _args.NewWorld is { Length: > 0 } n ? n : WorldSaves.NextDefaultName();
                var settings = new NewWorldSettings(entry, packs, worldName, _args.Seed ?? WorldSaves.DefaultSeed, _args.Creative);
                if (savePlan.ImmediateSaveAndQuit) world = StartNewWorld(settings);
                else StartGuardedLoad(gen => StartNewWorldAsync(settings, gen, saveWhenReady: savePlan.SaveWhenAsyncNewWorldReady));
            }
            else
            {
                GD.Print($"--itemset={choice}: {problem}");
                ShowMenu($"--itemset={choice}: {problem}");
            }
        }
        else
        {
            var menu = ShowMenu(null);
            if (_args.Menu is { } page) menu.OpenPage(page);
        }

        if (savePlan.ImmediateSaveAndQuit)
        {
            // With --frames or --seconds the world (started in the background) runs that long first (held controls, a
            // flying ship) and is saved then, in _Process; only an untimed --quit-after-save run saves and quits here.
            var error = world is null ? "no world was started" : world.Save();
            GD.Print(error is not null ? $"Not saved ({error}); quitting"
                : world!.HoldSaves ? "Not saved (the load is waiting for a confirmation); quitting"
                : "Saved; quitting (--quit-after-save)");
            GetTree().Quit(error is null ? 0 : 1);
        }
    }

    void TickTimedRun(double delta)
    {
        // --screenshot / --quit-after-save / standalone --seconds, --frames or --record: run until due, then act and quit.
        if (_timedDone || !_timedPolicy.ShouldTick || _screen is null or LoadingScreen or DedicatedServerRunner) return;
        int measureFrom = _timedPolicy.MeasureFromFrame;
        if (++_worldFrames == measureFrom)
        {
            _measureStartMs = Time.GetTicksMsec();
            PerfMonitor.Timers.ResetRun();
        }
        _worldSeconds += Math.Min(Math.Max(0, delta), ShipPhysics.MaxFrame);
        if (_timedPolicy.ShouldRecord && _args.RecordDir is { } record && _worldSeconds >= _nextRecord)
        {
            System.IO.Directory.CreateDirectory(record);
            if (GetViewport().GetTexture()?.GetImage() is { } frame)
                frame.SavePng(System.IO.Path.Combine(record, FormattableString.Invariant($"frame_{_recorded++:0000}.png")));
            _nextRecord = _worldSeconds + 1.0 / 15;
        }
        if (!_timedPolicy.IsDue(_worldFrames, _worldSeconds)) return;
        var seconds = (Time.GetTicksMsec() - _measureStartMs) / 1000.0;
        int measured = _worldFrames - measureFrom;
        if (seconds > 0 && measured > 0)
        {
            GD.Print(FormattableString.Invariant($"Measured {measured / seconds:0} FPS over {measured} frames"));
            GD.Print($"Frame timers (ms per frame, average/worst): {PerfMonitor.RunSummary()}");
        }
        var moment = FormattableString.Invariant($"frame {_worldFrames}, {_worldSeconds:0.###} s");
        _timedDone = true;
        if (_timedPolicy.ShouldScreenshot && _args.ScreenshotPath is { } screenshotPath)
        {
            GD.Print($"Taking the screenshot at {moment}");
            var image = GetViewport().GetTexture()?.GetImage();
            var error = image is not null ? image.SavePng(screenshotPath) : Error.Unavailable;
            GD.Print(error == Error.Ok ? $"Screenshot saved to {screenshotPath}" : $"Screenshot failed: {error}");
        }
        if (_timedPolicy.ShouldSave)
        {
            string? saveError = _screen is WorldView world
                ? world.HoldSaves ? "the load is waiting for a confirmation" : world.Save()
                : "no world is running";
            if (_screen is WorldView savingWorld && GodotObject.IsInstanceValid(savingWorld))
                savingWorld.Network?.Shutdown("Timed run complete");
            GD.Print(saveError is null ? $"Saved at {moment}; quitting (--quit-after-save)" : $"Not saved ({saveError}); quitting");
            GetTree().Quit(saveError is null ? 0 : 1);
            return;
        }
        if (_screen is WorldView activeWorld && GodotObject.IsInstanceValid(activeWorld))
            activeWorld.Network?.Shutdown("Timed run complete");
        if (!_timedPolicy.ShouldScreenshot)
            GD.Print($"Timed run complete at {moment}; quitting");
        GetTree().Quit(0);
    }

    ItemsetEntry? PickItemset(string choice, out string? problem)
    {
        problem = null;
        if (choice == "auto")
        {
            var entry = _library.Itemsets.FirstOrDefault(e => e.Pack == _library.BaseInstall) ?? _library.Itemsets.FirstOrDefault();
            if (entry is null) problem = "No itemsets were found.";
            return entry;
        }
        return _library.FindItemset(choice, out problem);
    }

    void ApplyNewWorldHooks(WorldView world)
    {
        if (_args.Showcase) world.Showcase();
        if (_args.DemoShip) world.DemoShip();
        // --give describes the first world only; a world picked later from the menu starts plain
        // (item ids there may mean something else entirely).
        if (!_hooksApplied && !world.Creative) world.Give(_args.Give);
        if (!_hooksApplied && !world.Creative) world.DropInFront(_args.Drop);
        ApplyHooks(world);
    }

    /// <summary>--open, --orientation, --launch, --turn-ship, --flight-assist, --fixed-camera, --dampeners, --pilot, --hold,
    /// --open-doors, --preview, --preview-space, --place, --place-on-ship, --preview-ship, --focus and --beacon apply to the first
    /// world, new or loaded, so a loaded world can be screenshotted the same way.</summary>
    void ApplyHooks(WorldView world)
    {
        if (_hooksApplied) return;
        _hooksApplied = true;
        // A timed/screenshot run takes no input: stray mouse or wheel events reaching the window would change the selection
        // or the view, and two runs with the same arguments would differ.
        if (_timedPolicy.ShouldLockInput) world.Player.InputLocked = true;
        if (_args.DebugHud) world.Player.DebugHud = true;
        if (_args.Orientation is { } orientation) world.Player.Mode.Orientation = Simulation.Shapes.Orientation.FromIndex(orientation);
        if (_args.Launch) world.LaunchConsole();
        if (_args.TurnShip is { } degrees) world.TurnShips(degrees);
        if (_args.BindConsole is { } bindMode) world.BindFirstConsole(bindMode == "close");
        if (_args.PlaceOnShip is { } onShip) world.AimAtShip(onShip, place: true);
        if (_args.BindCamera) world.BindFirstCamera();
        if (_args.OpenDoors) world.OpenDoors();
        if (_args.Preview is { } item && world.Preview(item) && _args.Place) world.PlacePreviewed();
        else if (_args.PreviewSpace is { } spaceItem && world.PreviewSpace(spaceItem))
        {
            if (_args.Place) world.PlaceSpacePreviewed();
        }
        else if (_args.Place) GD.PushWarning("--place: needs a --preview or --preview-space");
        if (_args.PreviewShip is { } shipItem) world.AimAtShip(shipItem, place: false);
        if (_args.Focus is { } focus) world.Focus(focus);
        if (_args.Select is { } selected) world.SelectItem(selected);
        if (_args.Beacon is { } beacon)
        {
            world.Player.EquipBeaconTool();
            if (beacon.Length > 0 && !world.Player.PlaceBeacon(beacon)) GD.PushWarning($"--beacon: '{beacon}' is not a beacon name");
        }
        // Piloting last: the hooks above aim and place from where the player stands.
        if (_args.FlightAssist is { } flightAssist) world.Player.FlightAssist = flightAssist;
        if (_args.FixedCamera is { } fixedCam) world.Player.FixedCamera = fixedCam;
        if (_args.Dampeners is { } dampeners) world.Player.Dampeners = dampeners;
        // With no ship yet, piloting waits for the --console commands, which may build one ("stress ship 6000").
        var pilotView = _args.Pilot switch
        {
            null => (FlyCamera.PilotView?)null,
            "chase" => FlyCamera.PilotView.Chase,
            "fixed" => FlyCamera.PilotView.Fixed,
            _ => FlyCamera.PilotView.Seat,
        };
        bool pilotAfterCommands = pilotView is not null && world.Grids.Ships.Count == 0 && _args.ConsoleCommands.Count > 0;
        if (pilotView is { } view && !pilotAfterCommands) world.PilotFirstShip(view);
        if (_args.Holds.Count > 0) world.Player.Hold(_args.Holds);
        MaybeStartHost(world);
        world.RunAutoexec();
        foreach (var cmd in _args.ConsoleCommands)
            world.DebugConsole.RunCommand(cmd);
        if (pilotAfterCommands) world.PilotFirstShip(pilotView!.Value);
        if (_args.Open is { } window) world.OpenWindow(window);
    }
}
