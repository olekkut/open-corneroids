using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class RockPaletteRulesTests
{
    [Fact]
    public void PickRockPalette_PrefersAsteroidBlocksWhenPresent()
    {
        var picked = RockPaletteRules.PickRockPalette(
            asteroidBlocks: [10, 11, 12, 13],
            opaqueGridBlocks: [1, 2],
            allGridBlocks: [1, 2, 3, 10, 11, 12, 13]);

        Assert.Equal([10, 11, 12, 13], picked);
    }

    [Fact]
    public void PickRockPalette_FallsBackToUpToThreeOpaqueGridBlocksWhenNoAsteroids()
    {
        var picked = RockPaletteRules.PickRockPalette(
            asteroidBlocks: [],
            opaqueGridBlocks: [2, 4, 6, 8],
            allGridBlocks: [1, 2, 4, 6, 8]);

        Assert.Equal([2, 4, 6], picked);
    }

    [Fact]
    public void PickRockPalette_CutoutOnlyItemset_FallsBackToAllGridBlocks()
    {
        // No asteroid blocks and no opaque single-cell blocks (all single-cell blocks are cutout, e.g. glass/windows).
        var picked = RockPaletteRules.PickRockPalette(
            asteroidBlocks: [],
            opaqueGridBlocks: [],
            allGridBlocks: [5, 7, 9, 11]);

        Assert.Equal([5, 7, 9], picked);
    }

    [Fact]
    public void PickRockPalette_EmptyPalette_ReturnsEmptyWithoutThrowing()
    {
        var picked = RockPaletteRules.PickRockPalette(
            asteroidBlocks: [],
            opaqueGridBlocks: [],
            allGridBlocks: []);

        Assert.Empty(picked);
    }
}
