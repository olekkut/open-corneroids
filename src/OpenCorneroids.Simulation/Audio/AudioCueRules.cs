// Ours: pure, Godot-free cue trigger and timing rules for doors, thrusters, and low-health heartbeat.

using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Audio;

/// <summary>
/// Pure gameplay-to-audio transition rules so the Godot audio layer only forwards events and renders sound.
/// </summary>
public static class AudioCueRules
{
    /// <summary>Health fraction at or below which the low-health heartbeat plays (30% of max health).</summary>
    public const float LowHealthThreshold = 0.30f;

    /// <summary>Minimum heartbeat interval near zero health, seconds.</summary>
    public const float MinHeartbeatIntervalSeconds = 0.72f;

    /// <summary>Heartbeat interval right at <see cref="LowHealthThreshold"/>, seconds.</summary>
    public const float MaxHeartbeatIntervalSeconds = 1.05f;

    /// <summary>Minimum thruster throttle considered actively pushing (matches <c>GridSystems.LightUp</c>).</summary>
    public const float ThrusterActiveThreshold = 0.001f;

    /// <summary>Residual throttle level while a thruster flame is winding down after throttle release.</summary>
    public const float ThrusterLitResidualThrottle = 0.15f;

    /// <summary>
    /// True when a door transitions from resting at an endpoint (closed or fully open) into motion during a frame tick.
    /// Covers both manual activation from rest and automatic closing after the open hold timer expires.
    /// </summary>
    public static bool ShouldPlayDoorMoveOnStep(DoorState previous, DoorState next)
    {
        bool startedOpening = previous.Open <= 0f && next.Open > 0f;
        bool startedClosing = previous.Open >= 1f && next.Open < 1f;
        return startedOpening || startedClosing;
    }

    /// <summary>
    /// True when toggling a door reverses it mid-travel (between endpoints); endpoint toggles are caught on the next
    /// motion step by <see cref="ShouldPlayDoorMoveOnStep"/> so they never double-trigger.
    /// </summary>
    public static bool ShouldPlayDoorMoveOnToggle(DoorState previous) =>
        previous.Open > 0f && previous.Open < 1f;

    /// <summary>
    /// Computes effective thruster audio throttle in [0, 1], dropping to 0 when unpowered or idle.
    /// </summary>
    public static float EffectiveThrusterThrottle(float throttle, bool lit, float availability)
    {
        if (!float.IsFinite(availability) || availability <= 0f)
            return 0f;
        if (float.IsFinite(throttle) && throttle > ThrusterActiveThreshold)
            return Math.Clamp(throttle, 0f, 1f);
        return lit ? ThrusterLitResidualThrottle : 0f;
    }

    /// <summary>
    /// Deterministic starting offset inside a looping thruster clip so identical thrusters on the same ship do not
    /// constructively phase-stack.
    /// </summary>
    public static float ThrusterLoopPhaseOffset(int objectId, float clipDurationSeconds)
    {
        if (!float.IsFinite(clipDurationSeconds) || clipDurationSeconds <= 0f)
            return 0f;
        unchecked
        {
            uint h = (uint)objectId * 2654435761u;
            float frac = (h >> 8) * (1f / 16777216f);
            return frac * clipDurationSeconds;
        }
    }

    /// <summary>
    /// Deterministic subtle pitch multiplier in [0.98, 1.02] so parallel identical thrusters sound organic.
    /// </summary>
    public static float ThrusterPitchDetune(int objectId)
    {
        unchecked
        {
            uint h = ((uint)objectId ^ 0x5BF03635u) * 2246822519u;
            float frac = (h >> 8) * (1f / 16777216f);
            return 0.98f + 0.04f * frac;
        }
    }

    /// <summary>
    /// Heartbeat period in seconds for the given health/maxHealth, or <see cref="float.PositiveInfinity"/> when
    /// above <see cref="LowHealthThreshold"/> or dead.
    /// </summary>
    public static float HeartbeatIntervalSeconds(double health, double maxHealth)
    {
        if (!double.IsFinite(health) || !double.IsFinite(maxHealth) || maxHealth <= 0.0 || health <= 0.0)
            return float.PositiveInfinity;
        double fraction = health / maxHealth;
        if (fraction > LowHealthThreshold)
            return float.PositiveInfinity;
        float t = (float)Math.Clamp(fraction / LowHealthThreshold, 0.0, 1.0);
        return MinHeartbeatIntervalSeconds + (MaxHeartbeatIntervalSeconds - MinHeartbeatIntervalSeconds) * t;
    }
}

/// <summary>
/// Stateful low-health heartbeat cadence timer (zero allocation). Returns true on frames where
/// <see cref="SoundCue.Heartbeat"/> should trigger.
/// </summary>
public struct HeartbeatTimer
{
    double _elapsed;
    bool _active;

    /// <summary>Resets internal cadence state (e.g. on death, respawn, or world unload).</summary>
    public void Reset()
    {
        _elapsed = 0.0;
        _active = false;
    }

    /// <summary>
    /// Advances the timer by <paramref name="deltaSeconds"/> and returns true when a heartbeat pulse is due.
    /// </summary>
    public bool Step(double deltaSeconds, bool alive, bool vulnerable, double health, double maxHealth)
    {
        if (!alive || !vulnerable)
        {
            Reset();
            return false;
        }

        float interval = AudioCueRules.HeartbeatIntervalSeconds(health, maxHealth);
        if (!float.IsFinite(interval))
        {
            Reset();
            return false;
        }

        if (!_active)
        {
            // Trigger first pulse right away upon entering low health, then repeat at interval.
            _active = true;
            _elapsed = 0.0;
            return true;
        }

        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0.0)
            return false;

        _elapsed += deltaSeconds;
        if (_elapsed < interval)
            return false;

        _elapsed -= interval;
        if (_elapsed >= interval)
            _elapsed = 0.0;
        return true;
    }
}
