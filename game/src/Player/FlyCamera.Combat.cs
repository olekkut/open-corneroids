using Godot;
using OpenCorneroids.Game.Audio;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.Audio;
using OpenCorneroids.Simulation.Player;

namespace OpenCorneroids.Game.Player;

public partial class FlyCamera
{
    // ---- damage, death and respawn (as in the original; every number is a setting) ----

    bool _dead;
    Vector3 _deathAt;
    readonly PlayerTouchState _touch = new();
    HeartbeatTimer _heartbeat;

    /// <summary>Health ran out and the death window is up.</summary>
    public bool IsDead => _dead;

    /// <summary>Creatures may go after the player: alive and in survival.</summary>
    public bool Targetable => !_dead && _mode is SurvivalMode;

    /// <summary>The body's centre, world space: the camera on foot, the console while seated.</summary>
    public Vector3 BodyCenter => ((Projectiles.ITarget)this).Center;

    /// <summary>
    /// A creature at <paramref name="source"/> overlaps the body: the player moves <paramref name="push"/> along
    /// <paramref name="away"/>, and when it hurts (<paramref name="damage"/> &gt; 0) and the last touch was over 0.7 s ago,
    /// as in the original, takes the damage, flies off at 5 u/s and the view jolts by 0.2 rad.
    /// </summary>
    public void Touched(Vector3 away, float push, double damage, Vector3 source)
    {
        var touch = _touch.TryApplyTouch(_dead, _seat is not null, _mode.Vulnerable, damage);
        if (touch.PushBody) GlobalPosition += away * push;
        if (!touch.TriggerDamage) return;
        SoundSystem.Current?.PlayWorld(SoundCue.CreatureBite, source);
        TakeDamage(damage, source);
        if (!PlayerCombatRules.ShouldApplyTouchKnockback(_dead, _seat is not null)) return;
        Motor.Velocity += PlayerCombatRules.TouchKnockbackVelocity(away.ToNumerics()).ToGodot();
        RotateObjectLocal(Vector3.Up, PlayerTouchState.ViewJoltRadians);
        RotateObjectLocal(Vector3.Right, PlayerTouchState.ViewJoltRadians);
        Orthonormalize();
    }

    /// <summary>The body: where the camera is on foot; at the console while seated, wherever the view is.</summary>
    Vector3 Projectiles.ITarget.Center => TryGetLiveSeat(out var seat)
        ? seat.Ship.ToGlobal((Vector3)seat.Cell + new Vector3(0.5f, 0.5f, 0.5f))
        : GlobalPosition;

    bool Projectiles.ITarget.Hittable => !_dead && !Motor.Noclip && _mode.Vulnerable;

    /// <summary>A shot soaks up at most the health the player has left, as in the original; armor then cuts what is
    /// taken.</summary>
    double Projectiles.ITarget.Absorb(double damage, Vector3 direction)
    {
        double absorbed = PlayerCombatRules.AbsorbShotDamage(damage, _mode.HealthLeft);
        if (absorbed > 0) TakeDamage(absorbed, GlobalPosition - direction);
        return absorbed;
    }

    /// <summary>
    /// Hurts the player by <paramref name="damage"/> (before armor) coming from <paramref name="source"/> (world space,
    /// null when it has no direction). As in the original any hit shows the red markers and throws the player out of a
    /// console seat (<c>sv_damage_seat_eject</c>).
    /// </summary>
    public void TakeDamage(double damage, Vector3? source)
    {
        if (_dead || !(damage > 0) || !_mode.Vulnerable) return;
        _mode.TakeDamage(damage);
        if (!_mode.IsDead) SoundSystem.Current?.PlayLocal(SoundCue.PlayerDamage);
        _hud.ShowDamage(ScreenAngle(source));
        if (PlayerCombatRules.ShouldEjectSeatOnDamage(_seat is not null, Rules.Bool(Simulation.Settings.Cvars.DamageSeatEject)))
            StandUp("Hit!", warning: true);
    }

    /// <summary>Which way <paramref name="source"/> lies on screen, clockwise from up; null (markers all round) when
    /// it has no direction or lies within about 20 degrees of straight ahead or behind.</summary>
    float? ScreenAngle(Vector3? source)
    {
        if (source is not { } s) return null;
        var local = GlobalBasis.Inverse() * (s - GlobalPosition);
        return PlayerCombatRules.DamageScreenAngle(local.ToNumerics());
    }

    /// <summary>Hitting a surface hard hurts: <c>sv_impact_damage</c> per m/s straight into it above
    /// <c>sv_impact_speed</c> (7 per m/s above 8, as in the original).</summary>
    void HurtByImpact()
    {
        float speed = Motor.Impact.Length();
        if (speed <= 0) return;
        int damage = Simulation.Combat.Damage.Impact(speed, Rules.Float(Simulation.Settings.Cvars.ImpactSpeed),
            Rules.Float(Simulation.Settings.Cvars.ImpactDamage));
        if (damage > 0) TakeDamage(damage, GlobalPosition + Motor.Impact.Normalized());
    }

    /// <summary>Runs death or revival at once without waiting for the next frame.</summary>
    public void NoticeDeath() => UpdateDeath(0);

    bool UpdateDeath(double delta)
    {
        if (!_dead && _mode.IsDead) Die();
        else if (_dead && !_mode.IsDead)
        {
            // Brought back without the Respawn button (heal, god, a switch to creative): stay where the body is.
            _dead = false;
            _hud.HideDeath();
            if (CanCaptureMouse) Input.MouseMode = Input.MouseModeEnum.Captured;
        }
        return _dead;
    }

    /// <summary>
    /// Death, as in the original: out of any seat, the hand emptied (the item stays in the inventory), consumable
    /// effects cleared, and the "You have died" window with its Respawn button.
    /// </summary>
    void Die()
    {
        UndoBob();
        _deathAt = GlobalPosition;
        if (_seat is not null) StandUp();
        StopActions();
        _bindTool = null;
        PutAwayBeaconTool();
        CloseBeaconDialog();
        _windows?.Close();
        _mode.OnDeath(_deathAt);
        _heartbeat.Reset();
        SoundSystem.Current?.PlayLocal(SoundCue.PlayerDeath);
        Motor.Velocity = Motor.Drift = Vector3.Zero;
        _dead = true;
        _hud.SetCenterPrompt("");
        _hud.ShowProgress(null);
        _hud.ShowDeath(Respawn);
        if (!_inputLocked) Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    /// <summary>
    /// Respawn, as in the original: <c>sv_respawn_min</c>..<c>sv_respawn_max</c> (64 to 95) metres from the death
    /// point, in a direction up every axis, never inside a block, facing back toward where the player died; health
    /// to 100 and suit power full.
    /// </summary>
    public void Respawn()
    {
        if (!_dead) return;
        float min = Rules.Float(Simulation.Settings.Cvars.RespawnMin), max = Rules.Float(Simulation.Settings.Cvars.RespawnMax);
        var spot = PlayerCombatRules.FindRespawnSpot(
            _deathAt.ToNumerics(),
            min,
            max,
            Random.Shared.NextDouble,
            candidate => PlayerMotor.Blocked(candidate.ToGodot(), _grids)).ToGodot();
        _dead = false;
        _hud.HideDeath();
        TeleportTo(spot);
        if ((_deathAt - spot).LengthSquared() > 1e-4f) LookAt(_deathAt, Vector3.Up);
        _bob.ResetOnExternalTransform();
        _heartbeat.Reset();
        _mode.OnRespawn();
        if (!_inputLocked) Input.MouseMode = Input.MouseModeEnum.Captured;
    }
}
