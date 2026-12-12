using System.Numerics;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Physics;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class AstronautInputMapperTests
{
    [Fact]
    public void BoostHeldWithoutPower_SetsBoostFalseAndBoostHeldTrue_AndSuppressesForwardThrust()
    {
        var forward = -Vector3.UnitZ;
        var input = AstronautInputMapper.Build(forward, forward, forwardHeld: true, boostHeld: true, tryPayBoost: () => false);

        Assert.False(input.Boost);
        Assert.True(input.BoostHeld);

        var nextVel = AstronautMotion.Step(Vector3.Zero, input, dt: 0.1f);
        Assert.Equal(Vector3.Zero, nextVel);
    }

    [Fact]
    public void BoostHeldWithPower_SetsBoostTrueAndBoostHeldTrue()
    {
        var forward = -Vector3.UnitZ;
        var input = AstronautInputMapper.Build(forward, forward, forwardHeld: true, boostHeld: true, tryPayBoost: () => true);

        Assert.True(input.Boost);
        Assert.True(input.BoostHeld);

        var nextVel = AstronautMotion.Step(Vector3.Zero, input, dt: 0.1f);
        Assert.True(nextVel.Z < -0.5f);
    }

    [Fact]
    public void BoostNotHeld_DoesNotChargeSuitPowerAndAllowsForwardThrust()
    {
        bool charged = false;
        var forward = -Vector3.UnitZ;
        var input = AstronautInputMapper.Build(forward, forward, forwardHeld: true, boostHeld: false, tryPayBoost: () => { charged = true; return true; });

        Assert.False(charged);
        Assert.False(input.Boost);
        Assert.False(input.BoostHeld);

        var nextVel = AstronautMotion.Step(Vector3.Zero, input, dt: 0.1f);
        Assert.True(nextVel.Z < -0.2f);
    }
}
