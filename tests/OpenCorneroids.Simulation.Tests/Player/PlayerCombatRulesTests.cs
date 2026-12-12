using System.Numerics;
using OpenCorneroids.Simulation.Combat;
using OpenCorneroids.Simulation.Player;

namespace OpenCorneroids.Simulation.Tests.Player;

public sealed class PlayerCombatRulesTests
{
    [Fact]
    public void TouchState_AppliesPushAndDamage_ThenEnforcesCooldown()
    {
        var touch = new PlayerTouchState();

        var first = touch.TryApplyTouch(dead: false, seated: false, vulnerable: true, damage: 10);
        Assert.True(first.PushBody);
        Assert.True(first.TriggerDamage);
        Assert.Equal(PlayerTouchState.DefaultCooldown, touch.CooldownRemaining, precision: 6);

        touch.Step(0.3);
        var duringCooldown = touch.TryApplyTouch(dead: false, seated: false, vulnerable: true, damage: 10);
        Assert.True(duringCooldown.PushBody);
        Assert.False(duringCooldown.TriggerDamage);

        touch.Step(0.4);
        Assert.Equal(0, touch.CooldownRemaining, precision: 6);
        var afterCooldown = touch.TryApplyTouch(dead: false, seated: false, vulnerable: true, damage: 10);
        Assert.True(afterCooldown.PushBody);
        Assert.True(afterCooldown.TriggerDamage);
    }

    [Fact]
    public void TouchState_RespectsDeadSeatedInvulnerableAndNonPositiveDamage()
    {
        var touch = new PlayerTouchState();

        var dead = touch.TryApplyTouch(dead: true, seated: false, vulnerable: true, damage: 10);
        Assert.False(dead.PushBody);
        Assert.False(dead.TriggerDamage);
        Assert.Equal(0, touch.CooldownRemaining);

        var invulnerable = touch.TryApplyTouch(dead: false, seated: false, vulnerable: false, damage: 10);
        Assert.True(invulnerable.PushBody);
        Assert.False(invulnerable.TriggerDamage);
        Assert.Equal(0, touch.CooldownRemaining);

        var zeroDamage = touch.TryApplyTouch(dead: false, seated: false, vulnerable: true, damage: 0);
        Assert.True(zeroDamage.PushBody);
        Assert.False(zeroDamage.TriggerDamage);
        Assert.Equal(0, touch.CooldownRemaining);

        var seated = touch.TryApplyTouch(dead: false, seated: true, vulnerable: true, damage: 15);
        Assert.False(seated.PushBody);
        Assert.True(seated.TriggerDamage);
        Assert.Equal(PlayerTouchState.DefaultCooldown, touch.CooldownRemaining, precision: 6);

        touch.Step(-1);
        touch.Step(double.NaN);
        Assert.Equal(PlayerTouchState.DefaultCooldown, touch.CooldownRemaining, precision: 6);

        touch.Reset();
        Assert.Equal(0, touch.CooldownRemaining);
    }

    [Fact]
    public void AbsorbShotDamage_CapsAtRemainingHealthAndRejectsInvalidInputs()
    {
        Assert.Equal(25, PlayerCombatRules.AbsorbShotDamage(25, healthLeft: 100));
        Assert.Equal(40, PlayerCombatRules.AbsorbShotDamage(75, healthLeft: 40));
        Assert.Equal(0, PlayerCombatRules.AbsorbShotDamage(0, healthLeft: 100));
        Assert.Equal(0, PlayerCombatRules.AbsorbShotDamage(-5, healthLeft: 100));
        Assert.Equal(0, PlayerCombatRules.AbsorbShotDamage(double.NaN, healthLeft: 100));
        Assert.Equal(0, PlayerCombatRules.AbsorbShotDamage(10, healthLeft: 0));
    }

    [Fact]
    public void SeatEjectAndKnockbackRules_MatchCombatState()
    {
        Assert.True(PlayerCombatRules.ShouldEjectSeatOnDamage(seated: true, ejectEnabled: true));
        Assert.False(PlayerCombatRules.ShouldEjectSeatOnDamage(seated: true, ejectEnabled: false));
        Assert.False(PlayerCombatRules.ShouldEjectSeatOnDamage(seated: false, ejectEnabled: true));

        Assert.True(PlayerCombatRules.ShouldApplyTouchKnockback(deadAfterDamage: false, seatedAfterDamage: false));
        Assert.False(PlayerCombatRules.ShouldApplyTouchKnockback(deadAfterDamage: true, seatedAfterDamage: false));
        Assert.False(PlayerCombatRules.ShouldApplyTouchKnockback(deadAfterDamage: false, seatedAfterDamage: true));

        Assert.Equal(new Vector3(5f, 0f, 0f), PlayerCombatRules.TouchKnockbackVelocity(Vector3.UnitX));
    }

    [Fact]
    public void DamageScreenAngle_ReturnsNullAheadOrBehindAndClockwiseAnglesAroundScreen()
    {
        Assert.Null(PlayerCombatRules.DamageScreenAngle(new Vector3(0f, 0f, -10f)));
        Assert.Null(PlayerCombatRules.DamageScreenAngle(new Vector3(0f, 0f, 10f)));
        Assert.Null(PlayerCombatRules.DamageScreenAngle(new Vector3(1f, 0f, -10f)));

        var up = PlayerCombatRules.DamageScreenAngle(new Vector3(0f, 5f, 0f));
        var right = PlayerCombatRules.DamageScreenAngle(new Vector3(5f, 0f, 0f));
        var left = PlayerCombatRules.DamageScreenAngle(new Vector3(-5f, 0f, 0f));
        var down = PlayerCombatRules.DamageScreenAngle(new Vector3(0f, -5f, 0f));

        Assert.NotNull(up);
        Assert.NotNull(right);
        Assert.NotNull(left);
        Assert.NotNull(down);
        Assert.Equal(0f, up!.Value, precision: 4);
        Assert.Equal(MathF.PI / 2f, right!.Value, precision: 4);
        Assert.Equal(-MathF.PI / 2f, left!.Value, precision: 4);
        Assert.Equal(MathF.PI, MathF.Abs(down!.Value), precision: 4);
    }

    [Fact]
    public void FindRespawnSpot_PicksFirstUnblockedCandidateWithinBand()
    {
        var death = new Vector3(10f, 20f, 30f);
        int rngIndex = 0;
        double[] units = [0.1, 0.2, 0.3, 0.0, 0.4, 0.5, 0.6, 0.5];
        int checks = 0;

        var spot = PlayerCombatRules.FindRespawnSpot(
            death,
            Damage.RespawnMin,
            Damage.RespawnMax,
            nextUnit: () => units[rngIndex++ % units.Length],
            isBlocked: _ => ++checks == 1);

        Assert.Equal(2, checks);
        var expected = Damage.RespawnPoint(death, 0.4, 0.5, 0.6, 0.5, Damage.RespawnMin, Damage.RespawnMax);
        Assert.Equal(expected, spot);
    }

    [Fact]
    public void FindRespawnSpot_StopsAfterMaxAttemptsAndReturnsLastCandidate()
    {
        var death = Vector3.Zero;
        int checks = 0;

        var spot = PlayerCombatRules.FindRespawnSpot(
            death,
            minDistance: 64f,
            maxDistance: 95f,
            nextUnit: () => 0.5,
            isBlocked: _ =>
            {
                checks++;
                return true;
            },
            maxAttempts: 5);

        Assert.Equal(5, checks);
        float distance = Vector3.Distance(death, spot);
        Assert.InRange(distance, 64f, 95f);
    }
}
