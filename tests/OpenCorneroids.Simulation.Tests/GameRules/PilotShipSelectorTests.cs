using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Shapes;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class PilotShipSelectorTests
{
    sealed record FakeGrid(string Name, bool IsAsteroid, Int3[] PoweredConsoles);

    [Fact]
    public void PickFirstPilotable_SkipsLeadingAsteroidAndSelectsShipWithPoweredConsole()
    {
        var grids = new[]
        {
            new FakeGrid("Asteroid", IsAsteroid: true, [new Int3(1, 1, 1)]),
            new FakeGrid("Derelict", IsAsteroid: false, []),
            new FakeGrid("Shuttle", IsAsteroid: false, [new Int3(3, 2, 4)]),
        };

        var picked = PilotShipSelector.PickFirstPilotable(grids, g => g.IsAsteroid, g => g.PoweredConsoles);

        Assert.NotNull(picked);
        Assert.Equal("Shuttle", picked.Value.Ship.Name);
        Assert.Equal(new Int3(3, 2, 4), picked.Value.ConsoleCell);
    }

    [Fact]
    public void PickFirstPilotable_OnlyAsteroidsOrUnpoweredShips_ReturnsNull()
    {
        var grids = new[]
        {
            new FakeGrid("Asteroid 1", IsAsteroid: true, [new Int3(0, 0, 0)]),
            new FakeGrid("Unpowered", IsAsteroid: false, []),
        };

        var picked = PilotShipSelector.PickFirstPilotable(grids, g => g.IsAsteroid, g => g.PoweredConsoles);

        Assert.Null(picked);
    }

    [Fact]
    public void PickFirstPilotable_EmptyList_ReturnsNull()
    {
        var picked = PilotShipSelector.PickFirstPilotable(Array.Empty<FakeGrid>(), g => g.IsAsteroid, g => g.PoweredConsoles);

        Assert.Null(picked);
    }
}
