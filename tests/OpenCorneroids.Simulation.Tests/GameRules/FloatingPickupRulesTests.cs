using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class FloatingPickupRulesTests
{
    [Fact]
    public void DeadPlayerAtZeroDistance_NeverStartsPickup()
    {
        bool ok = FloatingPickupRules.CanStartPickup(
            age: 1.0,
            pickupDelay: 0.0,
            playerDead: true,
            distance: 0f,
            pickupReach: 1.5f,
            inventoryHasRoom: true);

        Assert.False(ok);
        Assert.False(FloatingPickupRules.CanContinuePickup(playerDead: true));
    }

    [Fact]
    public void AlivePlayerWithinReachAfterDelayWithRoom_StartsPickup()
    {
        bool ok = FloatingPickupRules.CanStartPickup(
            age: 2.0,
            pickupDelay: 2.0,
            playerDead: false,
            distance: 1.5f,
            pickupReach: 1.5f,
            inventoryHasRoom: true);

        Assert.True(ok);
        Assert.True(FloatingPickupRules.CanContinuePickup(playerDead: false));
    }

    [Theory]
    [InlineData(0.5, 2.0, false, 0.2f, 1.5f, true)]   // pickup delay not elapsed
    [InlineData(5.0, 0.0, false, 1.6f, 1.5f, true)]   // out of reach
    [InlineData(5.0, 0.0, false, 0.1f, 1.5f, false)]  // inventory full
    [InlineData(double.NaN, 0.0, false, 0.1f, 1.5f, true)]
    [InlineData(5.0, 0.0, false, float.NaN, 1.5f, true)]
    public void IneligibleConditions_RefusePickup(
        double age,
        double pickupDelay,
        bool playerDead,
        float distance,
        float pickupReach,
        bool inventoryHasRoom)
    {
        Assert.False(FloatingPickupRules.CanStartPickup(age, pickupDelay, playerDead, distance, pickupReach, inventoryHasRoom));
    }
}
