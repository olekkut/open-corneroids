namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure rock-palette selection for asteroid generation: prefers single-cell asteroid blocks,
/// falls back to opaque single-cell blocks, and finally to any single-cell blocks (such as cutout-only itemsets).
/// </summary>
public static class RockPaletteRules
{
    public const int FallbackTakeLimit = 3;

    public static IReadOnlyList<ushort> PickRockPalette(
        IEnumerable<ushort> asteroidBlocks,
        IEnumerable<ushort> opaqueGridBlocks,
        IEnumerable<ushort> allGridBlocks,
        int fallbackLimit = FallbackTakeLimit)
    {
        ArgumentNullException.ThrowIfNull(asteroidBlocks);
        ArgumentNullException.ThrowIfNull(opaqueGridBlocks);
        ArgumentNullException.ThrowIfNull(allGridBlocks);

        int limit = Math.Max(0, fallbackLimit);

        var rocks = asteroidBlocks.ToList();
        if (rocks.Count > 0) return rocks;

        var opaque = opaqueGridBlocks.Take(limit).ToList();
        if (opaque.Count > 0) return opaque;

        return allGridBlocks.Take(limit).ToList();
    }
}
