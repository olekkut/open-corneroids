namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure liveness rules for the <c>"Control block"</c> console window: auto-closes the window and rejects key
/// assignment or camera-tool binding once the console block or its owning grid/ship has been removed.
/// </summary>
public static class ConsoleWindowLiveness
{
    public static bool IsConsoleAlive<TGrid>(
        TGrid? grid,
        Func<TGrid, bool> isGridAlive,
        Func<TGrid, bool> hasConsoleBlock)
        where TGrid : class =>
        grid is not null && isGridAlive(grid) && hasConsoleBlock(grid);

    public static bool ShouldAutoClose(bool consoleWindowOpen, Func<bool>? stillThere) =>
        consoleWindowOpen && stillThere is not null && !stillThere();

    public static bool CanMutateOrBind(bool consoleWindowOpen, Func<bool>? stillThere) =>
        consoleWindowOpen && (stillThere is null || stillThere());
}
