namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure liveness checks for cached player aim, block target, and pilot-seat references across frame boundaries
/// (for example when a projectile or creature breaks a block or destroys a ship between the camera's last raycast
/// and subsequent input handling or saving).
/// </summary>
public static class TargetLiveness
{
    public const ushort Air = 0;

    /// <summary>
    /// Resolves the palette block index of a cached target only when its grid is still alive and the block is not air.
    /// Never invokes <paramref name="readBlock"/> on a dead or removed grid.
    /// </summary>
    public static bool TryResolveBlock<TGrid>(
        bool hasTarget,
        TGrid? grid,
        Func<TGrid, bool> isGridAlive,
        Func<TGrid, ushort> readBlock,
        out ushort block)
        where TGrid : class
    {
        if (!hasTarget || grid is null || !isGridAlive(grid))
        {
            block = Air;
            return false;
        }

        block = readBlock(grid);
        return block != Air;
    }

    /// <summary>
    /// True only when a cached aim still points at a live grid whose hit cell remains solid.
    /// Never invokes <paramref name="isHitSolid"/> on a dead or removed grid.
    /// </summary>
    public static bool IsAimLive<TGrid>(
        bool hasAim,
        TGrid? grid,
        Func<TGrid, bool> isGridAlive,
        Func<TGrid, bool> isHitSolid)
        where TGrid : class =>
        hasAim && grid is not null && isGridAlive(grid) && isHitSolid(grid);

    /// <summary>True only when a cached pilot seat still references a live ship.</summary>
    public static bool IsSeatLive<TShip>(TShip? ship, Func<TShip, bool> isShipAlive)
        where TShip : class =>
        ship is not null && isShipAlive(ship);
}
