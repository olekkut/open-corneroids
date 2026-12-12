using Godot;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Player;

namespace OpenCorneroids.Game.Player;

public partial class FlyCamera
{
    /// <summary>How fast Z/X roll the astronaut, rad/s.</summary>
    public const float WalkRollRate = 2f;

    /// <summary>The player boards a ship when its blocks come within this of the eye, and leaves it beyond
    /// <see cref="LeaveReach"/>: 2.5 and 5 body radii.</summary>
    public const float BoardReach = BoardingRules.BoardReach, LeaveReach = BoardingRules.LeaveReach;

    ShipGrid? _riding;
    Transform3D _ridePose;      // the ridden ship's pose at the end of the last frame
    Vector3 _rideSpeed;         // its motion where the player was then, given back if the ship vanishes

    /// <summary>Riding a ship or asteroid (the boot icon).</summary>
    public bool Aboard => _riding is { } r && IsInstanceValid(r);

    /// <summary>The ship the player is aboard (moving with it), or null.</summary>
    public ShipGrid? Riding => _riding;

    /// <summary>The player's velocity in the world: their own plus, aboard a ship, the ship's motion where they are.</summary>
    public Vector3 WorldVelocity
    {
        get
        {
            bool riding = _riding is { } ship && IsInstanceValid(ship);
            var shipVelocity = riding ? _riding!.PointVelocity(GlobalPosition).ToNumerics() : System.Numerics.Vector3.Zero;
            return BoardingRules.WorldVelocity(Motor.Velocity.ToNumerics(), riding, shipVelocity).ToGodot();
        }
    }

    /// <summary>Locks the camera's up vector to the ship's deck while aboard (default off). K toggles; the setting is
    /// <c>cl_fixed_camera</c>.</summary>
    public bool FixedCamera
    {
        get => Settings.GameSettings.Cvars.Bool(Simulation.Settings.Cvars.FixedCamera);
        set => Settings.GameSettings.Cvars.Set(Simulation.Settings.Cvars.FixedCamera, value);
    }

    /// <summary>Moves the player with the ship they are aboard: where it went since last frame, turned with it, their own
    /// velocity turned with it too.</summary>
    void CarryWithShip()
    {
        if (_riding is not { } ship) return;
        if (!IsInstanceValid(ship) || !_grids.Contains(ship))
        {
            Motor.Velocity = BoardingRules.VelocityOnLeave(Motor.Velocity.ToNumerics(), _rideSpeed.ToNumerics()).ToGodot();
            _riding = null;
            return;
        }
        // The ship's own move since last frame, applied to the player as they are now, so mouse look, levelling and
        // recoil from between frames are kept.
        var moved = ship.GlobalTransform * _ridePose.AffineInverse();
        var carried = moved * GlobalTransform;
        GlobalTransform = new Transform3D(carried.Basis.Orthonormalized(), carried.Origin);
        Motor.Velocity = moved.Basis * Motor.Velocity;
    }

    /// <summary>
    /// Boards a ship whose blocks come within <see cref="BoardReach"/>, leaves the one aboard once its blocks are further
    /// than <see cref="LeaveReach"/>. Boarding pushes the player out of the ship first (<see cref="PlayerMotor.Board"/>)
    /// and takes the ship's motion out of the player's velocity, leaving gives it back, so nothing jumps.
    /// </summary>
    void UpdateBoarding()
    {
        if (_riding is { } ship && BoardingRules.ShouldLeaveShip(riding: true, PlayerMotor.Touches(ship, GlobalPosition, LeaveReach)))
        {
            Motor.Velocity = BoardingRules.VelocityOnLeave(Motor.Velocity.ToNumerics(), ship.PointVelocity(GlobalPosition).ToNumerics()).ToGodot();
            _riding = null;
        }
        if (_riding is null)
        {
            var ships = _grids.Ships;
            int candidate = BoardingRules.FindBoardCandidate(
                ships.Count,
                GlobalPosition.ToNumerics(),
                i =>
                {
                    var (center, radius) = ships[i].WorldExtent;
                    return (center.ToNumerics(), radius);
                },
                (i, reach) => PlayerMotor.Touches(ships[i], GlobalPosition, reach));
            if (candidate >= 0)
            {
                // Out of the ship before boarding it: one that closed faster than the gap between the reach and the
                // body in one frame would otherwise swallow the player.
                GlobalPosition = Motor.Board(GlobalPosition, ships[candidate], _grids);
                _riding = ships[candidate];
                if (FixedCamera) LevelAstronautView();
            }
        }
        RememberRide();
    }

    void RememberRide()
    {
        if (_riding is not { } ship) return;
        _ridePose = ship.GlobalTransform;
        _rideSpeed = ship.PointVelocity(GlobalPosition);
    }

    // ---- view bobbing (as in the original: the view shakes above 4 m/s, up to 0.02 rad at 8 m/s) ----

    readonly ViewBobState _bob = new();

    /// <summary>Takes last frame's shake out of the view, so look and aim work on the steady view.</summary>
    void UndoBob()
    {
        if (!_bob.TryConsumeUndo(out var offset)) return;
        RotateObjectLocal(Vector3.Right, -offset.Y);
        RotateObjectLocal(Vector3.Up, -offset.X);
    }

    void ApplyBob(float speed)
    {
        var offset = _bob.Apply(speed, Rules.Bool(Simulation.Settings.Cvars.ViewBobbing), _inputLocked,
            Random.Shared.NextDouble(), Random.Shared.NextDouble());
        if (offset == System.Numerics.Vector2.Zero) return;
        RotateObjectLocal(Vector3.Up, offset.X);
        RotateObjectLocal(Vector3.Right, offset.Y);
    }

    /// <summary>Pitch and yaw (no roll) that look along <paramref name="forward"/>, as mouse look keeps them.</summary>
    public static Vector3 LevelRotation(Vector3 forward) =>
        PlayerSeatRules.LevelEuler(forward.ToNumerics()).ToGodot();
}
