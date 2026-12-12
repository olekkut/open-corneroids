using System.Numerics;
using OpenCorneroids.Simulation.Player;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Tests.Player;

public sealed class PlayerSeatRulesTests
{
    [Fact]
    public void FindSeatEye_FallsBackInPriorityOrderAndDefaultsToFirstWhenAllSolid()
    {
        var center = new Vector3(0.5f, 0.5f, 0.5f);
        var up = Vector3.UnitY;
        var back = Vector3.UnitZ;

        // Candidate 0: (0.5, 1.4, 0.5) -> cell (0, 1, 0)
        // Candidate 1: (0.5, 1.4, 1.5) -> cell (0, 1, 1)
        // Candidate 2: (0.5, 0.5, 1.5) -> cell (0, 0, 1)
        // Candidate 3: (0.5, 1.05, 0.5) -> cell (0, 1, 0)
        var open = PlayerSeatRules.FindSeatEye(center, up, back, _ => false);
        Assert.Equal(center + up * PlayerSeatRules.SeatHeight, open);

        var roofBlocked = PlayerSeatRules.FindSeatEye(center, up, back, c => c == new Int3(0, 1, 0));
        Assert.Equal(center + back * PlayerSeatRules.SeatBack + up * PlayerSeatRules.SeatHeight, roofBlocked);

        var twoBlocked = PlayerSeatRules.FindSeatEye(center, up, back, c => c is (0, 1, 0) or (0, 1, 1));
        Assert.Equal(center + back * PlayerSeatRules.SeatBack, twoBlocked);

        var allSolid = PlayerSeatRules.FindSeatEye(center, up, back, _ => true);
        Assert.Equal(center + up * PlayerSeatRules.SeatHeight, allSolid);
    }

    [Fact]
    public void FindStandingEye_PicksNearestUnblockedDirectionAndFallsBackAbove()
    {
        var center = new Vector3(2f, 2f, 2f);

        // First direction is +Y at distance 1.
        var upSpot = PlayerSeatRules.FindStandingEye(
            center, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, eyeHeight: 0f,
            toGlobal: v => v,
            isBlocked: _ => false);
        Assert.Equal(new Vector3(2f, 3f, 2f), upSpot);

        // Block +Y at distance 1, expect +Z (back) at distance 1.
        var backSpot = PlayerSeatRules.FindStandingEye(
            center, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, eyeHeight: 0.25f,
            toGlobal: v => v,
            isBlocked: p => Vector3.Distance(p, new Vector3(2f, 3.25f, 2f)) < 0.01f);
        Assert.Equal(new Vector3(2f, 2.25f, 3f), backSpot);

        // All blocked -> fallback 2 m above center + lift.
        var fallback = PlayerSeatRules.FindStandingEye(
            center, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, eyeHeight: 0.5f,
            toGlobal: v => v,
            isBlocked: _ => true);
        Assert.Equal(new Vector3(2f, 4.5f, 2f), fallback);
    }

    [Fact]
    public void LevelEuler_ComputesPitchYawWithoutRollAndHandlesZero()
    {
        Assert.Equal(Vector3.Zero, PlayerSeatRules.LevelEuler(-Vector3.UnitZ));
        Assert.Equal(Vector3.Zero, PlayerSeatRules.LevelEuler(Vector3.Zero));

        var east = PlayerSeatRules.LevelEuler(Vector3.UnitX);
        Assert.Equal(0f, east.X, precision: 4);
        Assert.Equal(-MathF.PI / 2f, east.Y, precision: 4);
        Assert.Equal(0f, east.Z);

        var straightUp = PlayerSeatRules.LevelEuler(Vector3.UnitY);
        Assert.Equal(PlayerSeatRules.LevelPitchLimit, straightUp.X, precision: 4);
        Assert.Equal(0f, straightUp.Z);

        var straightDown = PlayerSeatRules.LevelEuler(-Vector3.UnitY);
        Assert.Equal(-PlayerSeatRules.LevelPitchLimit, straightDown.X, precision: 4);
    }

    [Fact]
    public void ComputeFlightAttitude_AndFormatSignedDegrees_ProduceExpectedValues()
    {
        var levelNorth = PlayerSeatRules.ComputeFlightAttitude(
            Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ,
            angularVelocity: new Vector3(MathF.PI / 18f, -MathF.PI / 9f, 0f));

        Assert.Equal(0, levelNorth.Heading);
        Assert.Equal(0f, levelNorth.Pitch, precision: 3);
        Assert.Equal(0f, levelNorth.Roll, precision: 3);
        Assert.Equal(10f, levelNorth.TurnDegreesPerSecond.X, precision: 3);
        Assert.Equal(20f, levelNorth.TurnDegreesPerSecond.Y, precision: 3);
        Assert.Equal(0f, levelNorth.TurnDegreesPerSecond.Z, precision: 3);

        // Facing +X (east): basisZ = -X, basisX = +Z, basisY = +Y.
        var east = PlayerSeatRules.ComputeFlightAttitude(Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitX, Vector3.Zero);
        Assert.Equal(90, east.Heading);

        Assert.Equal("+12", PlayerSeatRules.FormatSignedDegrees(11.6f));
        Assert.Equal("0", PlayerSeatRules.FormatSignedDegrees(0.2f));
        Assert.Equal("-5", PlayerSeatRules.FormatSignedDegrees(-4.8f));
    }
}
