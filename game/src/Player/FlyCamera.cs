using Godot;
using OpenCorneroids.Game.Audio;
using OpenCorneroids.Game.Ui;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.Audio;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Timing;

namespace OpenCorneroids.Game.Player;

/// <summary>
/// The astronaut's eyes and hands: free mouse look, WASD, Space up, Ctrl down, Z/X roll, L level, K fixed camera when
/// aboard, Shift boost, N toggles noclip, left/right mouse buttons use/place/mine according to <see cref="PlayMode"/>,
/// R/middle turn the block to place, E uses the targeted station, door or console, F edits a console's colour-group
/// bindings or inspects a power network, C/I opens the inventory, H toggles the optional flight assistant, F5 saves.
/// Aiming, mining and placing work on every grid (the world and the ships) through <see cref="GridSet"/>, as well as in
/// empty space (attaching within 16 units with a red indicator line, or starting a new floating ship).
/// </summary>
public partial class FlyCamera : Camera3D, Projectiles.ITarget
{
    static Simulation.Settings.CvarStore Rules => Settings.GameSettings.Cvars;

    /// <summary>Exposed so a save system can persist velocity and noclip.</summary>
    public PlayerMotor Motor { get; } = new();

    GridSet _grids = null!;
    Hud _hud = null!;
    PlayMode _mode = null!;
    GameWindows? _windows;
    DebugConsoleOverlay? _consoleOverlay;
    ChatOverlay? _chatOverlay;

    /// <summary>The rules in play, e.g. for <c>--orientation</c> and <c>--preview</c> to set the selection.</summary>
    public PlayMode Mode => _mode;

    /// <summary>Whether the F3 technical readout at the top-left of the HUD is visible.</summary>
    public bool DebugHud
    {
        get => _hud.DebugVisible;
        set => _hud.DebugVisible = value;
    }

    /// <summary>
    /// <c>--preview</c>: the aimed face held fixed (the grid, its solid cell and the empty cell in front of it) whatever
    /// the crosshair points at and however far away it is, so the camera can stand back far enough to frame a whole
    /// footprint. The highlight, the ghost, a placement and E/F all use it. The first mouse movement or key press lets
    /// go, and aiming is normal again.
    /// </summary>
    public Aim? PinnedAim { get; set; }

    /// <summary>
    /// Screenshot runs (<c>--screenshot</c>): mouse and keyboard are ignored and the mouse is not captured, so stray
    /// input reaching the window while it renders (a wheel tick, a nudge of the mouse) can't change the selection or
    /// the view, and two runs with the same arguments give the same picture.
    /// </summary>
    public bool InputLocked
    {
        get => _inputLocked;
        set
        {
            _inputLocked = value;
            Input.MouseMode = value ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Captured;
        }
    }
    bool _inputLocked;

    /// <summary>Whether a menu (the Game menu, Options, the welcome window) is up; set by the world.</summary>
    public Func<bool>? MenusOpen { get; set; }

    /// <summary>F5. Raised even while a window is open: saving changes nothing the window shows.</summary>
    public event Action? SaveRequested;

    /// <summary>Esc: the "Game menu", as in the original.</summary>
    public event Action? MenuRequested;

    /// <summary>F1: the welcome window, as in the original.</summary>
    public event Action? HelpRequested;

    bool WindowOpen => _windows?.IsOpen == true || _consoleOverlay?.IsOpen == true || _chatOverlay?.IsInputOpen == true || MenusOpen?.Invoke() == true || _beaconDialog is not null;

    bool CanCaptureMouse => MouseCapturePolicy.ShouldCaptureMouse(
        windowsOpen: _windows?.IsOpen == true,
        menusOpen: MenusOpen?.Invoke() == true,
        consoleOpen: _consoleOverlay?.IsOpen == true,
        beaconDialogOpen: _beaconDialog is not null,
        isDead: _dead,
        inputLocked: _inputLocked,
        chatOpen: _chatOverlay?.IsInputOpen == true);

    bool IsGridLive(BlockGrid grid) => IsInstanceValid(grid) && _grids.Contains(grid);

    /// <summary>Our own frame rate: <see cref="Engine.GetFramesPerSecond"/> averages whole seconds since startup, so
    /// right after a world loads it still reports the loading hitch ("FPS 1") for a while.</summary>
    double _fpsWindow;
    int _fpsFrames;
    string _fps = "--";

    /// <summary>The status line is written ten times a second, not every frame: building and laying out its text each
    /// frame costs more than it shows. Ours.</summary>
    readonly RefreshClock _statusClock = new(0.1);

    /// <param name="windows">The modal in-world windows (inventory, crafting, console binding, power network).</param>
    /// <param name="consoleOverlay">The drop-down developer/debug console toggled with <c>`</c>.</param>
    /// <param name="chatOverlay">The multiplayer Enter-activated chat overlay (inactive in single-player).</param>
    public void Setup(GridSet grids, Hud hud, PlayMode mode, GameWindows? windows, DebugConsoleOverlay? consoleOverlay = null, ChatOverlay? chatOverlay = null)
    {
        _grids = grids;
        _hud = hud;
        _mode = mode;
        _windows = windows;
        _consoleOverlay = consoleOverlay;
        _chatOverlay = chatOverlay;
        _mode.Push = kick => Motor.Velocity += kick;
        SetupOverlays(grids.World);
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    /// <summary>Switches the active <see cref="PlayMode"/> (e.g. between creative and survival via the debug console).</summary>
    public void SetMode(PlayMode mode)
    {
        StopActions();
        _bindTool = null;
        PutAwayBeaconTool();
        _mode?.Detach();
        _mode = mode;
        _mode.Push = kick => Motor.Velocity += kick;
    }

    /// <summary>Teleports the player to <paramref name="worldPos"/>, unmounting from any ship seat and zeroing velocity.</summary>
    public void TeleportTo(Vector3 worldPos)
    {
        if (_seat is not null) StandUp();
        _riding = null;
        PinnedAim = null;
        GlobalPosition = worldPos;
        Motor.Velocity = Vector3.Zero;
    }

    public override void _Process(double delta)
    {
        AdvanceHolds((float)Math.Min(delta, ShipPhysics.MaxFrame));
        ValidateBindTool();
        UpdateBeaconTool();
        _touch.Step(delta);
        UndoBob();
        ShowFlashlight();
        if (UpdateDeath(delta)) return;
        if (_heartbeat.Step(delta, alive: !_dead, vulnerable: _mode.Vulnerable, health: _mode.HealthLeft, maxHealth: _mode.MaxHealth))
            SoundSystem.Current?.PlayLocal(SoundCue.Heartbeat);

        // The ship went away, its console was broken, or its power network fell below zero: the pilot is thrown out.
        if (_seat is { } seat)
        {
            if (!TargetLiveness.IsSeatLive(seat.Ship, IsGridLive))
            {
                ClearLostSeat();
            }
            else if (ConsoleAt(seat.Ship, seat.Cell) is null)
            {
                StandUp();
            }
            else if (!seat.Ship.Systems.IsBlockActive(new BlockTarget(seat.Ship, seat.Cell, seat.Object)))
            {
                StandUp("Console lost power", warning: true);
            }
        }
        if (_seat is not null)
        {
            PilotProcess(delta);
            return;
        }

        // Aboard a ship the player goes where it went this frame (ShipPhysics has already moved it), turning with it.
        CarryWithShip();
        if (_riding is { } aboardShip && IsInstanceValid(aboardShip) && FixedCamera)
            LevelAstronautView();

        // Movement keys are ignored while a window is open (the player coasts to a stop), so typing in a window
        // can never fly the player into something unseen.
        bool windowOpen = WindowOpen;
        var input = new Vector3(
            Axis(GameInput.Right, GameInput.Left),
            Axis(GameInput.Up, GameInput.Down),
            Axis(GameInput.Back, GameInput.Forward));
        var basis = GlobalTransform.Basis;
        var keys = basis.X * input.X + basis.Y * input.Y + basis.Z * input.Z;
        float roll = (_riding is not null && FixedCamera) ? 0f : Axis(GameInput.RollLeft, GameInput.RollRight);
        if (roll != 0)
        {
            RotateObjectLocal(Vector3.Back, roll * WalkRollRate * (float)delta);
            Orthonormalize();
        }
        var motion = AstronautInputMapper.Build(keys.ToNumerics(), (-basis.Z).ToNumerics(), Held(GameInput.Forward), Held(GameInput.Boost), () => _mode.TryBoost(delta));
        UpdateBoarding();
        GlobalPosition = Motor.Step(GlobalPosition, motion, (float)delta, _grids, _riding);
        RememberRide();
        HurtByImpact();
        if (UpdateDeath(delta)) return;

        if (PinnedAim is { } pin)
        {
            (_hasTarget, _aim) = (TargetLiveness.IsAimLive(true, pin.Grid, IsGridLive, g => g.IsSolid(pin.Hit)), pin);
            if (!_hasTarget) PinnedAim = null;
            else _aimDistance = GlobalPosition.DistanceTo(_aim.Grid.ToGlobal((Vector3)_aim.Hit + new Vector3(0.5f, 0.5f, 0.5f)));
        }
        else
        {
            _hasTarget = _grids.Raycast(GlobalPosition, -GlobalTransform.Basis.Z, AimReach, out _aim, out _aimDistance);
        }
        if (_hasTarget) _target = _aim.Grid.TargetAt(_aim.Hit);

        bool captured = Input.MouseMode == Input.MouseModeEnum.Captured;
        if (!captured) _primaryHeld = false;
        _mode.View = (GlobalPosition, -GlobalTransform.Basis.Z, WorldVelocity);
        _mode.ViewUp = GlobalTransform.Basis.Y;
        _mode.AimDistance = _hasTarget ? _aimDistance : float.PositiveInfinity;

        ShowHighlight();
        ShowGhost();
        ShowBindOverlay();

        _mode.Update(delta, _hasTarget ? _target : null, drilling: PrimaryDown && !windowOpen && _bindTool is null && !_beaconTool);

        _hud.SetPiloting(false);
        _hud.BoardedVisible = _riding is { } currentShip && IsInstanceValid(currentShip);
        _hud.SetCrosshair(windowOpen ? Hud.CrosshairKind.Default
            : _bindTool is { Kind: BindToolKind.Camera } ? Hud.CrosshairKind.BindCamera
            : _bindTool is { Kind: BindToolKind.Triggers } ? Hud.CrosshairKind.BindBlocks
            : Hud.CrosshairKind.Default);
        _hud.SetCenterPrompt(BuildCenterPrompt());

        CountFrame(delta);
        if (!_statusClock.Due(delta))
        {
            ApplyBob(Motor.Velocity.Length());
            return;
        }

        var p = GlobalPosition;
        bool turnable = _bindTool is null && !_beaconTool && (_grids.Palette.IsObject(_mode.SelectedBlock) || _grids.Palette.IsTurnable(_mode.SelectedBlock));
        string bindStatus = _bindTool is { } bt
            ? (bt.Kind == BindToolKind.Camera ? "   [Camera binding tool]" : "   [Console binding tool]")
            : _beaconTool ? "   [Beacon tool]" : "";
        _hud.SetStatus(FormattableString.Invariant($"FPS {_fps}   position {p.X:0},{p.Y:0},{p.Z:0}") + (_riding is { } aboard ? $"   aboard {aboard.Name}" : "") +
                       _mode.Status + bindStatus +
                       (turnable ? $"   orientation {_mode.Orientation.Describe()}" : "") +
                       (TryGetLiveTarget(out var lookedTarget, out var looked)
                           ? $"   looking at {_grids.Palette.Item(looked).Name}{ShipNote(lookedTarget.Grid)}" : ""));
        ApplyBob(Motor.Velocity.Length());
    }

    void CountFrame(double delta)
    {
        if (_fpsFrames++ > 0) _fpsWindow += delta;
        if (_fpsWindow >= 0.5 || _fpsFrames > 120)
        {
            _fps = FormattableString.Invariant($"{(_fpsFrames - 1) / _fpsWindow:0}");
            (_fpsFrames, _fpsWindow) = (1, 0);
        }
    }

    static string ShipNote(BlockGrid grid) =>
        grid is ShipGrid ship
            ? (ship.IsAsteroid
                ? FormattableString.Invariant($" (Asteroid, {ship.BlockCount} blocks, mass {ship.Mass.Mass:0.#})")
                : FormattableString.Invariant($" ({ship.Name}, {ship.BlockCount} blocks, mass {ship.Mass.Mass:0.#})"))
            : "";
}
