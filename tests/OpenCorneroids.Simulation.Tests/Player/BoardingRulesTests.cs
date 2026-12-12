using System.Numerics;
using OpenCorneroids.Simulation.Physics;
using OpenCorneroids.Simulation.Player;

namespace OpenCorneroids.Simulation.Tests.Player;

public sealed class BoardingRulesTests
{
    [Fact]
    public void Reaches_HaveStrictHysteresisBand()
    {
        Assert.Equal(2.5f * RiderCollision.BodyRadius, BoardingRules.BoardReach, precision: 5);
        Assert.Equal(5f * RiderCollision.BodyRadius, BoardingRules.LeaveReach, precision: 5);
        Assert.True(BoardingRules.LeaveReach > BoardingRules.BoardReach);
    }

    [Fact]
    public void ShouldLeaveShip_OnlyWhenRidingAndOutsideLeaveReach()
    {
        Assert.False(BoardingRules.ShouldLeaveShip(riding: false, touchesWithinLeaveReach: false));
        Assert.False(BoardingRules.ShouldLeaveShip(riding: false, touchesWithinLeaveReach: true));
        Assert.False(BoardingRules.ShouldLeaveShip(riding: true, touchesWithinLeaveReach: true));
        Assert.True(BoardingRules.ShouldLeaveShip(riding: true, touchesWithinLeaveReach: false));
    }

    [Fact]
    public void FindBoardCandidate_CullsFarShipsAndPicksFirstTouchingShip()
    {
        var extents = new (Vector3 Center, float Radius)[]
        {
            (new Vector3(100f, 0f, 0f), 5f),
            (new Vector3(2f, 0f, 0f), 4f),
            (new Vector3(1f, 0f, 0f), 4f),
        };
        var touchedCalls = new List<int>();

        int chosen = BoardingRules.FindBoardCandidate(
            extents.Length,
            eye: Vector3.Zero,
            extentAt: i => extents[i],
            touchesAt: (i, reach) =>
            {
                Assert.Equal(BoardingRules.BoardReach, reach);
                touchedCalls.Add(i);
                return i == 2;
            });

        Assert.Equal(2, chosen);
        Assert.Equal([1, 2], touchedCalls);
    }

    [Fact]
    public void FindBoardCandidate_ReturnsNegativeOneWhenNoShipQualifies()
    {
        int chosen = BoardingRules.FindBoardCandidate(
            shipCount: 1,
            eye: Vector3.Zero,
            extentAt: _ => (new Vector3(50f, 0f, 0f), 2f),
            touchesAt: (_, _) => true);

        Assert.Equal(-1, chosen);
    }

    [Fact]
    public void VelocityHandoff_PreservesWorldVelocityOnLeave()
    {
        var relative = new Vector3(1f, 2f, -3f);
        var shipPoint = new Vector3(10f, -4f, 5f);

        Assert.Equal(relative, BoardingRules.WorldVelocity(relative, riding: false, shipPoint));
        var ridingWorld = BoardingRules.WorldVelocity(relative, riding: true, shipPoint);
        var afterLeave = BoardingRules.VelocityOnLeave(relative, shipPoint);

        Assert.Equal(new Vector3(11f, -2f, 2f), ridingWorld);
        Assert.Equal(ridingWorld, afterLeave);
    }
}
