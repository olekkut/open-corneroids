using OpenCorneroids.Simulation.Combat;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Items;
using static OpenCorneroids.Simulation.Tests.Items.Support.TestItems;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class ShotAttemptRulesTests
{
    static Suit CreateSuit() => new(Set());

    [Fact]
    public void TryHandShot_AtProjectileLimit_LeavesSuitPowerAndTriggerUntouched()
    {
        var suit = CreateSuit();
        double initialPower = suit.Power;
        var trigger = new Trigger();
        bool spawned = false;

        var outcome = ShotAttemptRules.TryHandShot(
            inFlight: 10,
            maxShots: 10,
            trigger: trigger,
            now: 1.0,
            reloadMs: 500,
            suit: suit,
            powerCost: 15,
            canSpawn: true,
            spawnShot: () => { spawned = true; return true; });

        Assert.Equal(ShotAttemptOutcome.AtCapacity, outcome);
        Assert.False(spawned);
        Assert.Equal(initialPower, suit.Power);
        Assert.Equal(0, trigger.Wait(1.0));
    }

    [Fact]
    public void TryHandShot_BelowLimitWithPower_SpendsPowerStartsReloadAndSpawns()
    {
        var suit = CreateSuit();
        double initialPower = suit.Power;
        var trigger = new Trigger();
        bool spawned = false;

        var outcome = ShotAttemptRules.TryHandShot(
            inFlight: 9,
            maxShots: 10,
            trigger: trigger,
            now: 2.0,
            reloadMs: 500,
            suit: suit,
            powerCost: 15,
            canSpawn: true,
            spawnShot: () => { spawned = true; return true; });

        Assert.Equal(ShotAttemptOutcome.Fired, outcome);
        Assert.True(spawned);
        Assert.Equal(initialPower - 15, suit.Power);
        Assert.True(trigger.Wait(2.0) > 0);
    }

    [Fact]
    public void TryHandShot_InsufficientPower_DoesNotStartReloadOrSpawn()
    {
        var suit = CreateSuit();
        var trigger = new Trigger();
        bool spawned = false;

        var outcome = ShotAttemptRules.TryHandShot(
            inFlight: 0,
            maxShots: 10,
            trigger: trigger,
            now: 1.0,
            reloadMs: 500,
            suit: suit,
            powerCost: suit.MaxPower + 10,
            canSpawn: true,
            spawnShot: () => { spawned = true; return true; });

        Assert.Equal(ShotAttemptOutcome.InsufficientPower, outcome);
        Assert.False(spawned);
        Assert.Equal(0, trigger.Wait(1.0));
    }

    [Fact]
    public void TryHandShot_SpawnRefused_RefundsPowerAndDoesNotStartReload()
    {
        var suit = CreateSuit();
        double initialPower = suit.Power;
        var trigger = new Trigger();

        var outcome = ShotAttemptRules.TryHandShot(
            inFlight: 0,
            maxShots: 10,
            trigger: trigger,
            now: 1.0,
            reloadMs: 500,
            suit: suit,
            powerCost: 20,
            canSpawn: true,
            spawnShot: () => false);

        Assert.Equal(ShotAttemptOutcome.SpawnRejected, outcome);
        Assert.Equal(initialPower, suit.Power);
        Assert.Equal(0, trigger.Wait(1.0));
    }

    [Fact]
    public void TryGunShot_AtProjectileLimit_ReturnsFalseWithoutStartingReload()
    {
        var trigger = new Trigger();
        bool spawned = false;

        bool fired = ShotAttemptRules.TryGunShot(
            inFlight: 512,
            maxShots: 512,
            trigger: trigger,
            now: 5.0,
            reloadMs: 1000,
            spawnShot: () => { spawned = true; return true; });

        Assert.False(fired);
        Assert.False(spawned);
        Assert.Equal(0, trigger.Wait(5.0));

        // Once a shot slot opens up, the gun can fire immediately at the same timestamp.
        bool firedAfter = ShotAttemptRules.TryGunShot(
            inFlight: 511,
            maxShots: 512,
            trigger: trigger,
            now: 5.0,
            reloadMs: 1000,
            spawnShot: () => { spawned = true; return true; });

        Assert.True(firedAfter);
        Assert.True(spawned);
        Assert.True(trigger.Wait(5.0) > 0);
    }
}
