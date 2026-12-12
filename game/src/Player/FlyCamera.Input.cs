using Godot;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Player;

namespace OpenCorneroids.Game.Player;

public partial class FlyCamera
{
    /// <summary>Radians per pixel at sensitivity 1, as in the original (its default 0.5 makes 0.005).</summary>
    const float BaseMouseSensitivity = 0.01f;

    /// <summary>Radians of turn per pixel of mouse movement: the base rate times <c>cl_sensitivity</c>.</summary>
    static float MouseSensitivity => BaseMouseSensitivity * Settings.GameSettings.Cvars.Float(Simulation.Settings.Cvars.Sensitivity);

    /// <summary>The <c>--hold</c> name for the primary mouse button, which has no input action of its own.</summary>
    public const string PrimaryHold = HoldScriptPlayer.PrimaryAction;

    readonly HoldScriptPlayer _holds = new();
    bool _primaryHeld;
    bool _secondaryHeld;
    SpotLight3D? _flashlight;
    bool _flashlightOn;

    /// <summary>The primary button is down: really (with the mouse captured, outside a screenshot run) or by --hold.</summary>
    bool PrimaryDown => (_primaryHeld && Input.MouseMode == Input.MouseModeEnum.Captured && !_inputLocked) ||
                        _holds.IsHeld(PrimaryHold);

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_inputLocked)
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_consoleOverlay?.IsOpen == true || _chatOverlay?.IsInputOpen == true) return;
        if (@event is InputEventMouseMotion or InputEventKey { Pressed: true }) PinnedAim = null;
        if (@event is InputEventKey { Pressed: true, Echo: false } fnKey)
        {
            if (fnKey.IsAction(GameInput.DebugConsole) ||
                fnKey.PhysicalKeycode is Key.Quoteleft or Key.Section ||
                fnKey.Keycode is Key.Quoteleft or Key.Asciitilde)
            {
                StopActions();
                _consoleOverlay?.Open();
                GetViewport().SetInputAsHandled();
                return;
            }
            if (fnKey.IsAction(GameInput.Save))
            {
                SaveRequested?.Invoke();
                GetViewport().SetInputAsHandled();
                return;
            }
            if (fnKey.IsAction(GameInput.DebugHud))
            {
                _hud.DebugVisible = !_hud.DebugVisible;
                GetViewport().SetInputAsHandled();
                return;
            }
            if (fnKey.IsAction(GameInput.ToggleHud))
            {
                _hud.HudVisible = !_hud.HudVisible;
                GetViewport().SetInputAsHandled();
                return;
            }
            if (fnKey.IsAction(GameInput.Help) && MouseCapturePolicy.CanOpenHelp(_dead, WindowOpen))
            {
                StopActions();
                HelpRequested?.Invoke();
                GetViewport().SetInputAsHandled();
                return;
            }
        }
        if (_dead)
        {
            // Dead: only the Respawn button (or Esc for the menu) does anything.
            if (@event is InputEventKey { Pressed: true, Echo: false } deadKey && GameInput.IsEscape(deadKey)) MenuRequested?.Invoke();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (WindowOpen)
        {
            WindowInput(@event);
            return;
        }
        // Multiplayer chat (Enter), as in the original: only active in multiplayer and never while another window is open.
        if (@event is InputEventKey { Pressed: true, Echo: false } chatKey &&
            chatKey.Keycode is Key.Enter or Key.KpEnter &&
            _chatOverlay?.IsMultiplayerActive == true)
        {
            StopActions();
            _chatOverlay.OpenInput();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_seat is not null)
        {
            PilotInput(@event);
            return;
        }

        bool captured = Input.MouseMode == Input.MouseModeEnum.Captured;
        switch (@event)
        {
            case InputEventMouseMotion motion when captured:
                RotateFootView(motion.Relative);
                break;
            case InputEventMouseButton { Pressed: true } when !captured:
                // The click that takes the mouse back is not also a mining click.
                Input.MouseMode = Input.MouseModeEnum.Captured;
                break;
            // A release counts only after a press seen in play: the click that took the mouse back, or a press made in
            // a window or the pilot's seat, does nothing when it comes up.
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false }:
                if (_primaryHeld)
                {
                    if (_bindTool is not null) ApplyBindToolClick();
                    else if (_beaconTool) ApplyBeaconToolClick();
                    else _mode.PrimaryReleased(GlobalPosition, LiveAim());
                }
                _primaryHeld = false;
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: false }:
                if (_secondaryHeld)
                {
                    if (_bindTool is not null) _bindTool = null;
                    else if (_beaconTool) PutAwayBeaconTool();
                    else _mode.SecondaryReleased();
                }
                _secondaryHeld = false;
                break;
            case InputEventMouseButton { Pressed: true } button:
                switch (button.ButtonIndex)
                {
                    case MouseButton.Left:
                        _primaryHeld = true;
                        if (_bindTool is null && !_beaconTool) _mode.PrimaryPressed(LiveTarget());
                        break;
                    case MouseButton.Right:
                        _secondaryHeld = true;
                        if (_bindTool is null && !_beaconTool) _mode.SecondaryPressed(GlobalPosition, LiveAim());
                        break;
                    case MouseButton.Middle:
                        if (_bindTool is null && !_beaconTool) Turn(NextOrientation);
                        break;
                    case MouseButton.WheelUp:
                        _bindTool = null;
                        PutAwayBeaconTool();
                        _mode.Cycle(-1);
                        break;
                    case MouseButton.WheelDown:
                        _bindTool = null;
                        PutAwayBeaconTool();
                        _mode.Cycle(1);
                        break;
                }
                break;
            case InputEventKey { Pressed: true, Echo: false } key:
                if (GameInput.IsEscape(key))
                {
                    StopActions();
                    MenuRequested?.Invoke();
                }
                else if (key.IsAction(GameInput.Noclip))
                    ToggleNoclip();
                else if (key.IsAction(GameInput.Level))
                {
                    LevelAstronautView();
                    _hud.Flash("View levelled");
                }
                else if (key.IsAction(GameInput.FixedCamera))
                    ToggleFixedCamera();
                else if (key.IsAction(GameInput.FlightAssist))
                    ToggleFlightAssist();
                else if (key.IsAction(GameInput.Inventory))
                    OpenInventory();
                else if (key.IsAction(GameInput.Interact))
                    Interact();
                else if (key.IsAction(GameInput.Edit))
                    EditBlock();
                else if (key.IsAction(GameInput.Flashlight))
                    ToggleFlashlight();
                else if (key.IsAction(GameInput.BeaconTool))
                    EquipBeaconTool();
                else if (key.IsAction(GameInput.Spin))
                    Turn(NextOrientation);
                else if (key.PhysicalKeycode is >= Key.Key1 and <= Key.Key8)
                {
                    _bindTool = null;
                    PutAwayBeaconTool();
                    _mode.Select((int)(key.PhysicalKeycode - Key.Key1));
                }
                break;
        }
    }

    void RotateFootView(Vector2 relative)
    {
        if (_riding is { } aboard && IsInstanceValid(aboard) && FixedCamera)
        {
            UndoBob();
            var shipBasis = aboard.GlobalTransform.Basis.Orthonormalized();
            var localForward = -(shipBasis.Inverse() * GlobalTransform.Basis.Z);
            var euler = LevelRotation(localForward);
            float pitch = Mathf.Clamp(euler.X - relative.Y * MouseSensitivity, -PlayerSeatRules.LevelPitchLimit, PlayerSeatRules.LevelPitchLimit);
            float yaw = euler.Y - relative.X * MouseSensitivity;
            GlobalTransform = new Transform3D(shipBasis * Basis.FromEuler(new Vector3(pitch, yaw, 0)), GlobalPosition);
            _bob.ResetOnExternalTransform();
            return;
        }
        // Free turning, as in the original: yaw and pitch about the astronaut's own axes, with no fixed up and no stop
        // at straight up or down. Z/X roll (see _Process); L levels again.
        RotateObjectLocal(Vector3.Up, -relative.X * MouseSensitivity);
        RotateObjectLocal(Vector3.Right, -relative.Y * MouseSensitivity);
        Orthonormalize();
    }

    void LevelAstronautView()
    {
        UndoBob();
        if (_riding is { } aboard && IsInstanceValid(aboard))
        {
            var shipBasis = aboard.GlobalTransform.Basis.Orthonormalized();
            var localForward = -(shipBasis.Inverse() * GlobalTransform.Basis.Z);
            GlobalTransform = new Transform3D(shipBasis * Basis.FromEuler(LevelRotation(localForward)), GlobalPosition);
            _bob.ResetOnExternalTransform();
            return;
        }
        Rotation = LevelRotation(-GlobalTransform.Basis.Z);
        _bob.ResetOnExternalTransform();
    }

    /// <summary>N: noclip, a cheat like the console's <c>noclip</c>, so it needs <c>sv_cheats 1</c>; turning noclip off
    /// always works.</summary>
    void ToggleNoclip()
    {
        if (!Motor.Noclip && !Settings.GameSettings.Cvars.CheatsEnabled)
        {
            _hud.Flash("Noclip is a cheat: type sv_cheats 1 in the console (`) first", warning: true);
            return;
        }
        Motor.Noclip = !Motor.Noclip;
        _hud.Flash(Motor.Noclip ? "Noclip on" : "Noclip off");
    }

    void ToggleFixedCamera()
    {
        FixedCamera = !FixedCamera;
        if (FixedCamera && _riding is { } aboard && IsInstanceValid(aboard))
            LevelAstronautView();
        _hud.Flash(FixedCamera ? "Fixed camera when aboard on" : "Fixed camera when aboard off");
    }

    void ToggleFlightAssist()
    {
        FlightAssist = !FlightAssist;
        (_mouseDelta, _mouseRate) = (Vector2.Zero, Vector3.Zero);
        if (_seat is not null)
        {
            (_seatYaw, _seatPitch) = (0, 0);
            UpdateSeatedControlsHint();
        }
        _hud.Flash(FlightAssist ? "Flight assistant on" : "Flight assistant off (console bindings)");
    }

    /// <summary>T: the helmet light, a spot along the view.</summary>
    void ToggleFlashlight()
    {
        if (_flashlight is null)
        {
            _flashlight = new SpotLight3D { SpotRange = 24, SpotAngle = 28, LightEnergy = 2.2f, ShadowEnabled = false, Visible = false };
            AddChild(_flashlight);
        }
        _flashlightOn = !_flashlightOn;
        ShowFlashlight();
        _hud.Flash(_flashlightOn ? (Settings.Visuals.LightingOn ? "Flashlight on" : "Flashlight on (Lighting is off in Graphics options)") : "Flashlight off");
    }

    /// <summary>The flashlight shines while switched on and dynamic lighting is on (<c>cl_lighting</c>).</summary>
    void ShowFlashlight()
    {
        if (_flashlight is not null) _flashlight.Visible = _flashlightOn && Settings.Visuals.LightingOn;
    }

    /// <summary>Seated: in console mode the mouse freelooks (and aims gun-console cannons) while bound colour-group keys
    /// fire thrusters and guns; in flight-assistant mode (H) the mouse steers and LMB fires all guns. E or Esc stands up.</summary>
    void PilotInput(InputEvent @event)
    {
        if (!TryGetLiveSeat(out var seat))
        {
            ClearLostSeat();
            return;
        }
        bool captured = Input.MouseMode == Input.MouseModeEnum.Captured;
        switch (@event)
        {
            case InputEventMouseMotion motion when captured:
                if (FlightAssist && !seat.Component.GunsOnly)
                {
                    _mouseDelta += motion.Relative;
                }
                else if (View == PilotView.Seat && BoundCameraPose(seat) is { } cam)
                {
                    // A camera block in use turns itself, not the seat's look, which waits where it was, as in the original.
                    seat.Ship.Consoles.CameraLooks.Rotate(cam.Cell, motion.Relative.X, motion.Relative.Y, MouseSensitivity, CameraPitchLimit);
                }
                else
                {
                    _seatYaw -= motion.Relative.X * MouseSensitivity;
                    _seatPitch = Mathf.Clamp(_seatPitch - motion.Relative.Y * MouseSensitivity, -1.48f, 1.48f);
                }
                break;
            case InputEventMouseButton { Pressed: true } when !captured:
                Input.MouseMode = Input.MouseModeEnum.Captured;
                break;
            // Held to fire the ship's guns in flight-assistant mode (see PilotProcess).
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } fire:
                _primaryHeld = fire.Pressed;
                break;
            case InputEventKey { Pressed: true, Echo: false } key:
                if (GameInput.IsEscape(key) || key.IsAction(GameInput.Interact))
                    StandUp();
                else if (key.IsAction(GameInput.FlightAssist))
                    ToggleFlightAssist();
                else if (key.IsAction(GameInput.FixedCamera))
                    ToggleFixedCamera();
                else if (FlightAssist && key.IsAction(GameInput.Dampeners))
                {
                    Dampeners = !Dampeners;
                    _hud.Flash($"Inertial dampeners {(Dampeners ? "on" : "off")}");
                }
                else if (key.IsAction(GameInput.PilotView))
                {
                    View = View == PilotView.Seat ? PilotView.Chase : PilotView.Seat;
                    _hud.Flash(View == PilotView.Seat ? "Seat view" : "Chase view");
                }
                break;
        }
    }

    /// <summary>While a window is open only the keys that close it count; the windows take their own clicks.</summary>
    void WindowInput(InputEvent @event)
    {
        if (_windows?.IsListeningForKey == true || _beaconDialog is not null) return;
        if (@event is InputEventKey { Pressed: true, Echo: false } key &&
            (GameInput.IsEscape(key) || key.IsAction(GameInput.Inventory) || key.IsAction(GameInput.Edit) || key.IsAction(GameInput.Help)
             || (key.IsAction(GameInput.Interact) && _windows?.IsContainerOpen == true)))
        {
            _windows!.Close();
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>
    /// <c>--hold</c>: holds each group of actions for its seconds, one group after another, as if their keys were down
    /// (the screenshot lock ignores the real keyboard, not these). Unknown action names are dropped with a warning.
    /// </summary>
    public void Hold(IEnumerable<(string[] Actions, float Seconds)> holds) =>
        _holds.Enqueue(holds, action => InputMap.HasAction(action), action => GD.PushWarning($"--hold: there is no action '{action}'"));

    /// <summary>The action is held: by a <c>--hold</c> now running, or by the player's own key (unless input is locked or
    /// a window is open).</summary>
    bool Held(string action) =>
        _holds.IsHeld(action) || (!_inputLocked && !WindowOpen && Input.IsActionPressed(action));

    void AdvanceHolds(float delta)
    {
        if (!_holds.TryAdvance(delta, out var released)) return;
        GD.Print(FormattableString.Invariant($"--hold: released {string.Join("+", released.Actions)} after {released.Seconds:0.##} s"));
        // Letting go of a held primary button acts as a real release does: a torch is thrown, a block placed. Only on
        // foot, as with real input: in a seat every click goes to the ship.
        if (released.PrimaryReleased && !_dead && !WindowOpen && _seat is null)
        {
            if (_bindTool is not null) ApplyBindToolClick();
            else if (_beaconTool) ApplyBeaconToolClick();
            else _mode.PrimaryReleased(GlobalPosition, LiveAim());
        }
    }

    /// <summary>A window opening mid-drill must not leave the drill running behind it.</summary>
    void StopActions()
    {
        _primaryHeld = _secondaryHeld = false;
        _mode.Update(0, null, drilling: false);
    }

    float Axis(string positive, string negative) => (Held(positive) ? 1f : 0f) - (Held(negative) ? 1f : 0f);
}
