using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class BlockLightRulesTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void IsLightVisible_RequiresBothLightingEnabledAndActivePower(
        bool lightingEnabled,
        bool blockActive,
        bool expected)
    {
        Assert.Equal(expected, BlockLightRules.IsLightVisible(lightingEnabled, blockActive));
    }

    [Fact]
    public void TogglingLightingOffAndBackOn_NeverIlluminatesUnpoweredBlock()
    {
        // Power lost while lighting is on -> light goes off.
        Assert.False(BlockLightRules.IsLightVisible(lightingEnabled: true, blockActive: false));

        // cl_lighting toggled 1 -> 0 -> 1: unpowered block stays off, powered block turns back on.
        Assert.False(BlockLightRules.IsLightVisible(lightingEnabled: false, blockActive: false));
        Assert.False(BlockLightRules.IsLightVisible(lightingEnabled: false, blockActive: true));
        Assert.False(BlockLightRules.IsLightVisible(lightingEnabled: true, blockActive: false));
        Assert.True(BlockLightRules.IsLightVisible(lightingEnabled: true, blockActive: true));
    }
}
