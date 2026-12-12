using OpenCorneroids.Simulation.Combat;
using OpenCorneroids.Simulation.Items;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>Result of attempting a player hand-weapon shot.</summary>
public enum ShotAttemptOutcome
{
    Fired,
    AtCapacity,
    Reloading,
    InsufficientPower,
    SpawnRejected,
}

/// <summary>
/// Pure shot-attempt orchestration for hand weapons and ship guns: enforces projectile capacity
/// (<c>sv_projectile_limit</c>) before spending suit power, starting reload timers, spawning shots, kicking the weapon,
/// or applying recoil.
/// </summary>
public static class ShotAttemptRules
{
    public static int EffectiveLimit(int maxShots) => Math.Max(1, maxShots);

    public static bool HasCapacity(int inFlight, int maxShots) => inFlight < EffectiveLimit(maxShots);

    /// <summary>
    /// Attempts a player hand-weapon shot in strict order: capacity -> reload -> spawnability -> suit power -> spawn
    /// -> reload cooldown. At capacity, neither <paramref name="suit"/> nor <paramref name="trigger"/> is mutated and
    /// <paramref name="spawnShot"/> is not invoked.
    /// </summary>
    public static ShotAttemptOutcome TryHandShot(
        int inFlight,
        int maxShots,
        Trigger trigger,
        double now,
        int reloadMs,
        Suit suit,
        double powerCost,
        bool canSpawn,
        Func<bool> spawnShot)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(suit);
        ArgumentNullException.ThrowIfNull(spawnShot);

        if (!HasCapacity(inFlight, maxShots)) return ShotAttemptOutcome.AtCapacity;
        if (trigger.Wait(now) > 0) return ShotAttemptOutcome.Reloading;
        if (!canSpawn) return ShotAttemptOutcome.SpawnRejected;
        double powerBefore = suit.Power;
        if (!suit.TryUse(powerCost)) return ShotAttemptOutcome.InsufficientPower;
        if (!spawnShot())
        {
            double delta = suit.Power - powerBefore;
            if (delta != 0) suit.TryUse(delta);
            return ShotAttemptOutcome.SpawnRejected;
        }
        trigger.TryFire(now, reloadMs);
        return ShotAttemptOutcome.Fired;
    }

    /// <summary>
    /// Attempts a ship-gun shot in strict order: capacity -> reload check -> spawn -> reload cooldown.
    /// At capacity, <paramref name="trigger"/> does not enter cooldown and <paramref name="spawnShot"/> is not invoked.
    /// </summary>
    public static bool TryGunShot(
        int inFlight,
        int maxShots,
        Trigger trigger,
        double now,
        int reloadMs,
        Func<bool> spawnShot)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(spawnShot);

        if (!HasCapacity(inFlight, maxShots)) return false;
        if (trigger.Wait(now) > 0) return false;
        if (!spawnShot()) return false;
        trigger.TryFire(now, reloadMs);
        return true;
    }
}
