using System.Numerics;
using OpenCorneroids.Simulation.Combat;

namespace OpenCorneroids.Simulation.Player;

/// <summary>What a creature overlap causes before damage is applied.</summary>
/// <param name="PushBody">Whether to separate the body along the push-away vector (only while alive and not seated).</param>
/// <param name="TriggerDamage">Whether the touch deals damage now and starts the touch cooldown.</param>
public readonly record struct TouchResolution(bool PushBody, bool TriggerDamage);

/// <summary>
/// Tracks the per-player cooldown between damaging creature touches: 0.7 s after each hit, with 5 u/s knockback and a
/// 0.2 rad view jolt, as in the original.
/// </summary>
public sealed class PlayerTouchState
{
    /// <summary>Seconds before a creature's touch can hurt again, as in the original.</summary>
    public const double DefaultCooldown = 0.7;

    /// <summary>Velocity added away from the creature on a damaging touch, u/s, as in the original.</summary>
    public const float KnockbackSpeed = 5f;

    /// <summary>View jolt applied on local up and right axes on a damaging touch, radians, as in the original.</summary>
    public const float ViewJoltRadians = 0.2f;

    /// <summary>Seconds left before another touch can hurt.</summary>
    public double CooldownRemaining { get; private set; }

    /// <summary>Advances the touch cooldown timer by <paramref name="delta"/> seconds.</summary>
    public void Step(double delta)
    {
        if (delta > 0 && double.IsFinite(delta))
            CooldownRemaining = Math.Max(0, CooldownRemaining - delta);
    }

    /// <summary>Clears any active touch cooldown.</summary>
    public void Reset() => CooldownRemaining = 0;

    /// <summary>
    /// Evaluates a creature overlap: while dead nothing happens; while standing the body is pushed apart; when
    /// <paramref name="damage"/> is positive, the cooldown has elapsed and the player is vulnerable, the hit triggers
    /// damage and restarts the cooldown.
    /// </summary>
    public TouchResolution TryApplyTouch(bool dead, bool seated, bool vulnerable, double damage, double cooldown = DefaultCooldown)
    {
        if (dead) return default;
        bool pushBody = !seated;
        bool triggerDamage = damage > 0 && double.IsFinite(damage) && CooldownRemaining <= 0 && vulnerable;
        if (triggerDamage)
            CooldownRemaining = cooldown > 0 && double.IsFinite(cooldown) ? cooldown : 0;
        return new TouchResolution(pushBody, triggerDamage);
    }
}

/// <summary>
/// Pure player combat, hurt-indicator, seat-ejection, and respawn-search rules shared across game and server logic.
/// </summary>
public static class PlayerCombatRules
{
    /// <summary>Maximum random attempts when looking for an unblocked respawn spot.</summary>
    public const int RespawnAttempts = 64;

    /// <summary>
    /// Squared sine threshold for directional damage markers: sources within about 20 degrees of straight ahead or
    /// behind show all-round markers instead of a single directional angle.
    /// </summary>
    public const float DamageAngleConeThresholdSq = 0.12f;

    /// <summary>
    /// A shot soaks up at most the health the player has left, as in the original; armor then cuts what is taken.
    /// </summary>
    public static double AbsorbShotDamage(double incomingDamage, double healthLeft)
    {
        if (!(incomingDamage > 0) || !double.IsFinite(incomingDamage)) return 0;
        if (!(healthLeft > 0) || !double.IsFinite(healthLeft)) return 0;
        return Math.Min(incomingDamage, healthLeft);
    }

    /// <summary>Whether taking damage ejects the player from a console seat (<c>sv_damage_seat_eject</c>).</summary>
    public static bool ShouldEjectSeatOnDamage(bool seated, bool ejectEnabled) => seated && ejectEnabled;

    /// <summary>Whether creature touch knockback and view jolt apply after damage (and any seat ejection) ran.</summary>
    public static bool ShouldApplyTouchKnockback(bool deadAfterDamage, bool seatedAfterDamage) =>
        !deadAfterDamage && !seatedAfterDamage;

    /// <summary>Knockback velocity impulse from a creature touch along <paramref name="away"/>.</summary>
    public static Vector3 TouchKnockbackVelocity(Vector3 away) => away * PlayerTouchState.KnockbackSpeed;

    /// <summary>
    /// Which way a damage source at <paramref name="localSourceOffset"/> (in camera-local space, where +X is right and
    /// +Y is up) lies on screen, clockwise from up; null (markers all round) when it lies within about 20 degrees of
    /// straight ahead or behind.
    /// </summary>
    public static float? DamageScreenAngle(Vector3 localSourceOffset)
    {
        if (new Vector2(localSourceOffset.X, localSourceOffset.Y).LengthSquared() <
            DamageAngleConeThresholdSq * localSourceOffset.LengthSquared())
            return null;
        return MathF.Atan2(localSourceOffset.X, localSourceOffset.Y);
    }

    /// <summary>
    /// Searches up to <paramref name="maxAttempts"/> random candidates in the respawn band around
    /// <paramref name="deathPoint"/> and returns the first spot not blocked by geometry (or the last candidate if all
    /// attempts were blocked).
    /// </summary>
    public static Vector3 FindRespawnSpot(
        Vector3 deathPoint,
        float minDistance,
        float maxDistance,
        Func<double> nextUnit,
        Func<Vector3, bool> isBlocked,
        int maxAttempts = RespawnAttempts)
    {
        var spot = deathPoint;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            var candidate = Damage.RespawnPoint(
                deathPoint,
                nextUnit(), nextUnit(), nextUnit(), nextUnit(),
                minDistance, maxDistance);
            spot = candidate;
            if (!isBlocked(candidate)) break;
        }
        return spot;
    }
}
