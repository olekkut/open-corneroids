namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure selector for <c>WorldView.PilotFirstShip</c>: skips floating/static asteroids (<c>IsAsteroid</c>) and picks
/// the first non-asteroid ship that has a powered console.
/// </summary>
public static class PilotShipSelector
{
    public static (TShip Ship, TCell ConsoleCell)? PickFirstPilotable<TShip, TCell>(
        IEnumerable<TShip> grids,
        Func<TShip, bool> isAsteroid,
        Func<TShip, IEnumerable<TCell>> poweredConsoles)
        where TShip : class
        where TCell : struct
    {
        ArgumentNullException.ThrowIfNull(grids);
        ArgumentNullException.ThrowIfNull(isAsteroid);
        ArgumentNullException.ThrowIfNull(poweredConsoles);

        foreach (var grid in grids)
        {
            if (isAsteroid(grid)) continue;
            foreach (var cell in poweredConsoles(grid))
                return (grid, cell);
        }
        return null;
    }
}
