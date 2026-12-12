using OpenCorneroids.Simulation.Shapes;
using OpenCorneroids.Simulation.Ships;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure placement and fit rules for starting a new floating ship in empty space: centres the initial block in the
/// ship grid (<c>(gridSize - rotatedSize) / 2</c>) and validates fleet cap and block fit before paying from
/// inventory so refused placements never lose items or leave empty ships behind.
/// </summary>
public static class FloatingShipPlacement
{
    public static (Int3 Origin, string? Problem) PlanOrigin(Int3 rotatedSize, int gridSize = Launch.ShipGridSize)
    {
        if (gridSize <= 0 ||
            rotatedSize.X <= 0 || rotatedSize.Y <= 0 || rotatedSize.Z <= 0 ||
            rotatedSize.X > gridSize || rotatedSize.Y > gridSize || rotatedSize.Z > gridSize)
        {
            return (Int3.Zero, $"No room: block ({rotatedSize.X}x{rotatedSize.Y}x{rotatedSize.Z}) is too large for a {gridSize}³ ship grid");
        }

        var origin = new Int3(
            (gridSize - rotatedSize.X) / 2,
            (gridSize - rotatedSize.Y) / 2,
            (gridSize - rotatedSize.Z) / 2);
        return (origin, null);
    }

    public static (bool Placed, string? Problem) TryExecute(
        Int3 rotatedSize,
        int existingShipCount,
        long existingShipCells,
        Func<bool> pay,
        Func<Int3, bool> placeAtOrigin,
        int gridSize = Launch.ShipGridSize)
    {
        if (Launch.FleetProblem(existingShipCount, existingShipCells) is { } fleetProblem)
            return (false, fleetProblem);

        var (origin, fitProblem) = PlanOrigin(rotatedSize, gridSize);
        if (fitProblem is not null)
            return (false, fitProblem);

        if (!pay())
            return (false, null);

        return placeAtOrigin(origin)
            ? (true, null)
            : (false, "No room: block did not fit in the new ship grid");
    }
}
