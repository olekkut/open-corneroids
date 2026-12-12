using Godot;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Game.Ui;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Player;
using OpenCorneroids.Simulation.Shapes;
using OpenCorneroids.Simulation.Ships;

namespace OpenCorneroids.Game.Player;

public partial class FlyCamera
{
    /// <summary>Pilot's top speed request in flight-assistant mode, m/s; Shift multiplies it by <see cref="PilotBoost"/>. Ours, tunable.</summary>
    public const float PilotSpeed = 30f;
    public const float PilotBoost = 2f;
    /// <summary>Turn rate a held key asks for, and the most the mouse may ask for in flight-assistant mode, rad/s. Ours, tunable.</summary>
    public const float PilotTurnRate = 0.9f, MaxTurnRate = 1.8f;

    /// <summary>Time constant smoothing the mouse's turn request, seconds, so a mouse that reports only some frames
    /// still asks for a steady turn.</summary>
    const float MouseSmoothing = 0.08f;

    /// <summary>Where the pilot sits: a console block (a grid cell, or an object) of a ship.</summary>
    sealed record Seat(ShipGrid Ship, Vector3I Cell, WorldObject? Object, ConsoleComponent Component);

    public enum PilotView { Seat, Chase, Fixed }

    Seat? _seat;
    Vector2 _mouseDelta;
    Vector3 _mouseRate;
    float _seatYaw, _seatPitch;
    /// <summary>While a camera block is the view: the seat's own look (global), which waits unturned, as in the
    /// original; null otherwise.</summary>
    Basis? _seatLookBehindCamera;

    /// <summary>What the HUD's speed cone is turned by: the seat's look even while a camera block is the view, as in the
    /// original, or the view itself with <c>cl_speed_cone_follows_view</c> 1 (Ours).</summary>
    Basis ConeBasis => _seatLookBehindCamera is { } seatLook && !Settings.GameSettings.Cvars.Bool(Simulation.Settings.Cvars.SpeedConeFollowsView)
        ? seatLook : GlobalTransform.Basis;

    static readonly HashSet<Int3> EmptyTargets = [];

    /// <summary>The ship being piloted, or null when standing.</summary>
    public ShipGrid? PilotShip => TryGetLiveSeat(out var seat) ? seat.Ship : null;

    /// <summary>Ours: raised when the local player sits at or stands up from a ship console (for multiplayer seat sync).</summary>
    public event Action<BlockGrid, Int3, bool>? ConsoleSeatChanged;

    /// <summary>How the camera follows the ship while piloting. <see cref="PilotView.Fixed"/> (a screenshot hook) leaves
    /// it where it was when the pilot sat down.</summary>
    public PilotView View { get; set; } = PilotView.Seat;

    /// <summary>Our optional automatic flight assistant (default off: seated pilots use the original's console
    /// colour-group key bindings). H toggles; the setting is <c>cl_flight_assist</c>.</summary>
    public bool FlightAssist
    {
        get => Settings.GameSettings.Cvars.Bool(Simulation.Settings.Cvars.FlightAssist);
        set => Settings.GameSettings.Cvars.Set(Simulation.Settings.Cvars.FlightAssist, value);
    }

    /// <summary>Inertial dampeners: in flight-assistant mode, also brings the ship to rest when nothing is asked. G toggles.</summary>
    public bool Dampeners { get; set; } = true;

    bool TryGetLiveSeat(out Seat seat)
    {
        if (_seat is { } current && TargetLiveness.IsSeatLive(current.Ship, IsGridLive))
        {
            seat = current;
            return true;
        }
        seat = default!;
        return false;
    }

    SeatSessionState CurrentSeatSession() => new(
        Seated: _seat is not null,
        HasSeatLookBehindCamera: _seatLookBehindCamera is not null,
        PrimaryHeld: _primaryHeld,
        SecondaryHeld: _secondaryHeld,
        PilotingHud: _seat is not null,
        SelectionVisible: _hud.SelectionVisible,
        ShowingOnFootControls: _seat is null,
        BoardedVisible: _riding is not null);

    void ApplySeatExit(SeatSessionState next, ShipGrid? shipToBoard)
    {
        if (!next.Seated) _seat = null;
        if (!next.HasSeatLookBehindCamera) _seatLookBehindCamera = null;
        // A button held to fire the guns must not place or use anything when it comes up on foot.
        _primaryHeld = next.PrimaryHeld;
        _secondaryHeld = next.SecondaryHeld;
        _hud.SetPiloting(next.PilotingHud);
        _hud.SelectionVisible = next.SelectionVisible;
        _riding = next.BoardedVisible ? shipToBoard : null;
        _hud.BoardedVisible = next.BoardedVisible;
        if (next.ShowingOnFootControls)
            _hud.SetControls(_mode.Controls + "   F5 save");
    }

    void ClearLostSeat()
    {
        var look = _seatLookBehindCamera;
        ApplySeatExit(SeatExitTransition.OnShipDestroyed(CurrentSeatSession()), shipToBoard: null);
        if (look is { } seatLook)
        {
            GlobalBasis = new Basis(seatLook.GetRotationQuaternion());
            _bob.ResetOnExternalTransform();
        }
    }

    /// <summary>E on a ship's console: sit down and fly it.</summary>
    void Pilot(ShipGrid ship, BlockTarget console)
    {
        var cell = console.Object is { } obj ? obj.Origin.ToGodot() : console.Cell;
        Sit(ship, cell);
    }

    /// <summary>
    /// Sits at the console at <paramref name="cell"/> of <paramref name="ship"/> (a console grid block there, or a
    /// console object whose origin it is) and takes the controls. Refused when the console has no power, as in the
    /// original. Returns false when there is no powered console there.
    /// </summary>
    public bool Sit(ShipGrid ship, Vector3I cell)
    {
        if (ConsoleAt(ship, cell) is not { } seat) return false;
        if (!ship.Systems.IsBlockActive(new BlockTarget(ship, seat.Cell, seat.Object)))
        {
            _hud.Flash("Console has no power", warning: true);
            return false;
        }
        StopActions();
        _bindTool = null;
        PinnedAim = null;
        _hasTarget = false;
        _highlight.Visible = _ghostFootprint.Visible = _ghostModel.Visible = _attachLine.Visible = _bindOverlay.Visible = false;
        if (_facing is not null) _facing.Visible = false;
        _seat = seat;
        _hud.SelectionVisible = false;
        _hud.BoardedVisible = false;
        _hud.SetCrosshair(Hud.CrosshairKind.Default);
        _hud.SetCenterPrompt("");
        (_mouseDelta, _mouseRate) = (Vector2.Zero, Vector3.Zero);
        (_seatYaw, _seatPitch) = (0, 0);
        Motor.Velocity = Vector3.Zero;
        _riding = null;
        UpdateSeatedControlsHint();
        _bob.ResetOnExternalTransform();
        FollowShip();
        _hud.SetPiloting(true, ship.LinearVelocity, ConeBasis, FlightAssist && !seat.Component.GunsOnly, Dampeners);
        ConsoleSeatChanged?.Invoke(ship, seat.Cell.ToInt3(), true);
        return true;
    }

    void UpdateSeatedControlsHint()
    {
        if (_seat is null) return;
        if (_seat.Component.GunsOnly)
        {
            _hud.SetControls("Gun console: bound keys fire cannons · mouse aims · V view · E or Esc stand up   F5 save");
        }
        else if (FlightAssist)
        {
            _hud.SetControls("Piloting (Flight assistant, H for console keys): W/S/A/D · Space/Ctrl · mouse/arrows pitch/yaw · Z/X roll · " +
                             "Shift boost · G dampeners · LMB fire guns · V view · E/Esc stand up   F5 save");
        }
        else
        {
            _hud.SetControls("Piloting (Console bindings, H for flight assistant): bound group keys fire thrusters/guns · " +
                             "mouse look · V view · E or Esc stand up   F5 save");
        }
    }

    /// <summary>The seat at a console of <paramref name="ship"/> at <paramref name="cell"/> (a console grid block, or the
    /// origin of a console object), or null when no console is there (any more).</summary>
    Seat? ConsoleAt(ShipGrid ship, Vector3I cell)
    {
        var obj = ship.ObjectAtOrigin(cell) ?? ship.ObjectAt(cell);
        var block = obj?.Block ?? ship.Get(cell);
        return block != BlockPalette.Air && _grids.Palette.Item(block).Get<ConsoleComponent>() is { } comp
            ? new Seat(ship, cell, obj, comp)
            : null;
    }

    /// <summary>
    /// Leaves the seat: the player stands at the nearest free spot beside the console (<see cref="StandingSpot"/>),
    /// aboard the ship and at rest on it, so they move with it, looking the way the camera did.
    /// </summary>
    public void StandUp(string message = "Standing", bool warning = false)
    {
        if (_seat is not { } seat) return;
        if (!TargetLiveness.IsSeatLive(seat.Ship, IsGridLive))
        {
            ClearLostSeat();
            if (warning) _hud.Flash(message, warning: true);
            return;
        }
        var (eye, _) = StandingSpot();
        var look = _seatLookBehindCamera ?? GlobalBasis;
        ApplySeatExit(SeatExitTransition.StandUp(CurrentSeatSession()), shipToBoard: seat.Ship);
        ConsoleSeatChanged?.Invoke(seat.Ship, seat.Cell.ToInt3(), false);
        GlobalPosition = eye;
        // Facing the way the seat did, roll and all (unless FixedCamera levels to the ship's deck); from a camera block's
        // view, the seat's own look, which waited while the camera turned, as in the original.
        GlobalBasis = new Basis(look.GetRotationQuaternion());
        _bob.ResetOnExternalTransform();
        Motor.Velocity = Vector3.Zero;
        if (FixedCamera) LevelAstronautView();
        RememberRide();
        if (warning) _hud.Flash(message, warning: true);
    }

    /// <summary>
    /// Where the pilot would stand up: the first spot, nearest first, beside the console (above it, behind, to the
    /// sides, in front, below, in the console's own axes) where the body is free of every grid, with the ship's velocity
    /// at that point. Saving while piloting stores this, so a load starts standing there.
    /// </summary>
    public (Vector3 Eye, Vector3 Velocity) StandingSpot()
    {
        if (!TryGetLiveSeat(out var seat)) return (GlobalPosition, WorldVelocity);
        var ship = seat.Ship;
        var frame = ConsoleFrame(seat);
        var center = SeatCenter(seat);
        var eye = PlayerSeatRules.FindStandingEye(
            center.ToNumerics(),
            frame.X.ToNumerics(),
            frame.Y.ToNumerics(),
            frame.Z.ToNumerics(),
            PlayerMotor.EyeHeight,
            local => ship.ToGlobal(local.ToGodot()).ToNumerics(),
            candidate =>
            {
                var pos = candidate.ToGodot();
                return _grids.All.Any(g => PlayerMotor.BodyOverlaps(g, pos, g.IsSolid));
            }).ToGodot();
        return (eye, ship.PointVelocity(eye));
    }

    /// <summary>The console's axes in the ship's local frame: right, up, back (the pilot looks along −Z).</summary>
    static Basis ConsoleFrame(Seat seat) => seat.Object is { } obj
        ? TurnBasis(obj.Orientation)
        : TurnBasis(seat.Ship.TurnOf(seat.Cell));

    /// <summary>
    /// The pilot's eye, ship-local: <see cref="PlayerSeatRules.SeatHeight"/> above the console's centre, or, when that
    /// point is inside a solid cell of the ship (a roof or a dashboard right over the console), the first free fallback.
    /// </summary>
    static Vector3 SeatEye(Seat seat, Basis frame) =>
        PlayerSeatRules.FindSeatEye(
            SeatCenter(seat).ToNumerics(),
            frame.Y.ToNumerics(),
            frame.Z.ToNumerics(),
            cell => seat.Ship.IsSolid(cell.ToGodot())).ToGodot();

    static Vector3 SeatCenter(Seat seat) =>
        seat.Object is { } obj ? obj.ModelBox.GetCenter() : seat.Cell + new Vector3(0.5f, 0.5f, 0.5f);

    HashSet<Int3> HeldConsoleTargets(Seat seat)
    {
        var consoleState = seat.Ship.Consoles.TryGet(seat.Cell.ToInt3());
        if (consoleState is null) return EmptyTargets;
        bool realInput = !_inputLocked && !WindowOpen;
        HashSet<string>? heldKeys = null;
        for (int i = 0; i < consoleState.GroupCount; i++)
        {
            var key = consoleState.Groups[i].Key;
            if (!GameInput.IsConsoleKeyHeld(key, Held, realInput)) continue;
            heldKeys ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            heldKeys.Add(key);
        }
        return heldKeys is null ? EmptyTargets : seat.Ship.Consoles.ActiveTargets(seat.Cell.ToInt3(), heldKeys);
    }

    /// <summary>
    /// What the pilot asks of the ship this frame: by default (<see cref="FlightAssist"/> = false), the thrusters bound
    /// to currently held console colour-group keys (<see cref="PilotRequest.Console"/>, as in the original); when
    /// <see cref="FlightAssist"/> is on, a velocity and spin command for the automatic thrust allocator.
    /// </summary>
    public PilotRequest PilotControls(float delta)
    {
        if (_seat is not { } seat)
        {
            _mouseDelta = Vector2.Zero;
            return default;
        }
        if (seat.Component.GunsOnly)
        {
            _mouseDelta = Vector2.Zero;
            return PilotRequest.Console(EmptyTargets);
        }
        if (!FlightAssist)
        {
            _mouseDelta = Vector2.Zero;
            return PilotRequest.Console(HeldConsoleTargets(seat));
        }

        var move = new Vector3(Axis(GameInput.Right, GameInput.Left), Axis(GameInput.ShipUp, GameInput.ShipDown),
            Axis(GameInput.Back, GameInput.Forward));
        if (move.LengthSquared() > 1) move = move.Normalized();
        float speed = PilotSpeed * (Held(GameInput.Boost) ? PilotBoost : 1);
        var keys = new Vector3(Axis(GameInput.PitchUp, GameInput.PitchDown), Axis(GameInput.YawLeft, GameInput.YawRight),
            Axis(GameInput.RollLeft, GameInput.RollRight)) * PilotTurnRate;
        // Mouse up (negative Y) is nose up, a positive turn about the console's right axis; mouse right yaws right.
        var mouse = delta > 0 ? new Vector3(-_mouseDelta.Y, -_mouseDelta.X, 0) * (MouseSensitivity / delta) : Vector3.Zero;
        _mouseDelta = Vector2.Zero;
        _mouseRate = _mouseRate.Lerp(mouse, 1 - Mathf.Exp(-Math.Max(0, delta) / MouseSmoothing));
        var turn = keys + _mouseRate;
        if (turn.Length() > MaxTurnRate) turn = turn.Normalized() * MaxTurnRate;
        var frame = ConsoleFrame(seat);
        return new PilotRequest((frame * (move * speed)).ToNumerics(), (frame * turn).ToNumerics(), Dampeners, UseFlightAssist: true);
    }

    /// <summary>
    /// Resolves a powered camera block bound to <paramref name="seat"/>'s console, if any, returning its ship-local frame,
    /// eye position and cell (its origin, which keys its look). The eye is the block's centre, as in the original: the
    /// camera is see-through, so the hull blocks around it do not wall the view in. <c>cl_camera_eye_forward</c> (Ours)
    /// moves it that far past the front face instead (<see cref="CameraLook.EyeOutsideDistance"/>), when the cell it
    /// lands in is free.
    /// </summary>
    (Basis Frame, Vector3 Eye, Int3 Cell)? BoundCameraPose(Seat seat)
    {
        if (seat.Ship.Consoles.TryGet(seat.Cell.ToInt3())?.Camera is not { } camInt3) return null;
        var camCell = camInt3.ToGodot();
        var camObj = seat.Ship.ObjectAtOrigin(camCell) ?? seat.Ship.ObjectAt(camCell);
        var camBlock = camObj?.Block ?? seat.Ship.Get(camCell);
        if (camBlock == BlockPalette.Air || _grids.Palette.Item(camBlock).Kind != "camera") return null;
        if (!seat.Ship.Systems.IsBlockActive(new BlockTarget(seat.Ship, camCell, camObj))) return null;

        var turn = camObj?.Orientation ?? seat.Ship.TurnOf(camCell);
        var basis = TurnBasis(turn);
        var center = camObj?.ModelBox.GetCenter() ?? (Vector3)camCell + new Vector3(0.5f, 0.5f, 0.5f);
        // Centre to front face along the camera's front (basis.Z is its back): half a cell, or half the model's depth.
        float halfDepth = camObj is null ? 0.5f : Mathf.Abs(basis.Z.Dot(camObj.ModelBox.Size)) * 0.5f;
        var eye = center;
        if (CameraLook.EyeOutsideDistance(Settings.GameSettings.Cvars.Float(Simulation.Settings.Cvars.CameraEyeForward), halfDepth) is { } distance)
        {
            var outside = center - basis.Z * distance;
            var outsideCell = (Vector3I)outside.Floor();
            // Do not block on the camera object's own bounding-box cell when it has no solid grid block.
            if (!seat.Ship.IsSolid(outsideCell) ||
                (seat.Ship.Get(outsideCell) == BlockPalette.Air && seat.Ship.ObjectAt(outsideCell) == camObj))
            {
                eye = outside;
            }
        }
        return (basis, eye, camInt3);
    }

    /// <summary><c>cl_camera_pitch_limit</c> in radians.</summary>
    static float CameraPitchLimit =>
        CameraLook.PitchLimitRadians(Settings.GameSettings.Cvars.Float(Simulation.Settings.Cvars.CameraPitchLimit));

    /// <summary>A camera block's look as a turn of its rest frame: yaw about its up, then pitch about its right, no
    /// roll, as in the original.</summary>
    static Basis CameraLookBasis(CameraLook look) => Basis.FromEuler(new Vector3(look.Pitch, look.Yaw, 0));

    /// <summary>Puts the camera where the view mode has it: at the bound camera block (if powered) or the seat, or
    /// chasing the ship from behind; <see cref="PilotView.Fixed"/> leaves it.</summary>
    void FollowShip()
    {
        if (_seat is not { } seat) return;
        var ship = seat.Ship;
        var frame = ConsoleFrame(seat);
        bool freeLook = !FlightAssist || seat.Component.GunsOnly;
        var lookOffset = freeLook ? Basis.FromEuler(new Vector3(_seatPitch, _seatYaw, 0)) : Basis.Identity;
        _seatLookBehindCamera = null;
        switch (View)
        {
            case PilotView.Seat:
                if (BoundCameraPose(seat) is { } cam)
                {
                    // The camera's own look (the flight assistant, ours, steers with the mouse and keeps it at rest).
                    var look = freeLook ? CameraLookBasis(ship.Consoles.CameraLooks.Get(cam.Cell).Clamped(CameraPitchLimit)) : Basis.Identity;
                    GlobalTransform = ship.GlobalTransform * new Transform3D(cam.Frame * look, cam.Eye);
                    _seatLookBehindCamera = ship.GlobalTransform.Basis.Orthonormalized() * (frame * lookOffset);
                }
                else
                    GlobalTransform = ship.GlobalTransform * new Transform3D(frame * lookOffset, SeatEye(seat, frame));
                break;
            case PilotView.Chase:
                var basis = ship.GlobalTransform.Basis.Orthonormalized() * (frame * lookOffset);
                var com = ship.ToGlobal(ship.Mass.CenterOfMass.ToGodot());
                float distance = ship.LocalExtent.Radius * 2.2f + 4;
                GlobalPosition = com + basis.Z * distance + basis.Y * (distance * 0.35f);
                LookAt(com, basis.Y);
                break;
        }
    }

    /// <summary>
    /// A frame in the pilot's seat: the camera follows the ship, doors keep moving, bound cannons fire when their group
    /// key is held (or all guns on LMB in flight-assistant mode), and the HUD shows speed and the 3D velocity cone.
    /// </summary>
    void PilotProcess(double delta)
    {
        var seat = _seat!;
        var ship = seat.Ship;
        FollowShip();
        _mode.Update(delta, null, drilling: false);

        if (!WindowOpen && _mode.Shots is { } shots)
        {
            double now = Time.GetTicksMsec() / 1000.0;
            if (!FlightAssist || seat.Component.GunsOnly)
            {
                var bound = HeldConsoleTargets(seat);
                if (bound.Count > 0)
                {
                    Vector3? aimDir = seat.Component.GunsOnly ? -GlobalTransform.Basis.Z : null;
                    shots.FireBoundGuns(ship, bound, aimDir, now);
                }
            }
            else if (PrimaryDown)
            {
                shots.FireGuns(ship, now);
            }
        }

        _hud.BoardedVisible = false;
        _hud.SetCrosshair(Hud.CrosshairKind.Default);
        _hud.SetCenterPrompt("");
        _hud.SetPiloting(true, ship.LinearVelocity, ConeBasis, FlightAssist && !seat.Component.GunsOnly, Dampeners);

        CountFrame(delta);
        if (!_statusClock.Due(delta)) return;

        var (supply, demand, _) = ship.Systems.PowerSummary;
        float balance = supply - demand;
        var (position, attitude) = FlightReadout(seat);
        string controlMode = seat.Component.GunsOnly ? "gun console"
            : FlightAssist ? $"flight assistant (dampeners {(Dampeners ? "on" : "off")})"
            : "console bindings";
        _hud.SetStatus(FormattableString.Invariant(
            $"FPS {_fps}   piloting {ship.Name} ({controlMode})   position {position.X:0},{position.Y:0},{position.Z:0}   speed {ship.LinearVelocity.Length():0.0} m/s   ") +
            FormattableString.Invariant($"heading {attitude.Heading}°  pitch {PlayerSeatRules.FormatSignedDegrees(attitude.Pitch)}°  roll {PlayerSeatRules.FormatSignedDegrees(attitude.Roll)}°   ") +
            $"turning pitch {PlayerSeatRules.FormatSignedDegrees(attitude.TurnDegreesPerSecond.X)}  yaw {PlayerSeatRules.FormatSignedDegrees(attitude.TurnDegreesPerSecond.Y)}  roll {PlayerSeatRules.FormatSignedDegrees(attitude.TurnDegreesPerSecond.Z)} °/s\n" +
            FormattableString.Invariant($"mass {ship.Mass.Mass:0.#}   power balance {(balance >= 0 ? "+" : "")}{balance:0.#} ({supply:0.#}/{demand:0.#})   ") +
            FormattableString.Invariant($"thrusters {ship.Systems.Firing}/{ship.Systems.Thrusters.Count} firing   ") +
            $"view {View.ToString().ToLowerInvariant()}");
    }

    static (Vector3 Position, FlightAttitude Attitude) FlightReadout(Seat seat)
    {
        var ship = seat.Ship;
        var basis = ship.GlobalTransform.Basis.Orthonormalized() * ConsoleFrame(seat);
        var attitude = PlayerSeatRules.ComputeFlightAttitude(
            basis.X.ToNumerics(), basis.Y.ToNumerics(), basis.Z.ToNumerics(),
            ship.AngularVelocity.ToNumerics());
        return (ship.ToGlobal(ship.Mass.CenterOfMass.ToGodot()), attitude);
    }
}
