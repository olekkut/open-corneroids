using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Shapes;
using OpenCorneroids.Simulation.Ships;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class FloatingShipPlacementTests
{
    [Fact]
    public void PlanOrigin_CentersSingleAndLargeBlocksInsideShipGrid()
    {
        var (singleOrigin, singleProblem) = FloatingShipPlacement.PlanOrigin(new Int3(1, 1, 1));
        Assert.Null(singleProblem);
        Assert.Equal(new Int3(31, 31, 31), singleOrigin);

        // A 40x2x4 block would overflow if placed at (32,32,32) in a 64^3 grid, but fits cleanly when centred.
        var (largeOrigin, largeProblem) = FloatingShipPlacement.PlanOrigin(new Int3(40, 2, 4));
        Assert.Null(largeProblem);
        Assert.Equal(new Int3(12, 31, 30), largeOrigin);
        Assert.True(largeOrigin.X + 40 <= Launch.ShipGridSize);
    }

    [Fact]
    public void PlanOrigin_RejectsOversizedBlockExceedingShipGrid()
    {
        var (_, problem) = FloatingShipPlacement.PlanOrigin(new Int3(65, 1, 1));

        Assert.NotNull(problem);
    }

    [Fact]
    public void TryExecute_WhenFleetCapHit_DoesNotConsumeItem()
    {
        int stock = 5;
        bool placedCalled = false;

        var (placed, problem) = FloatingShipPlacement.TryExecute(
            new Int3(1, 1, 1),
            existingShipCount: WorldSaveFormat.MaxShips,
            existingShipCells: 0,
            pay: () => { stock--; return true; },
            placeAtOrigin: _ => { placedCalled = true; return true; });

        Assert.False(placed);
        Assert.NotNull(problem);
        Assert.Equal(5, stock);
        Assert.False(placedCalled);
    }

    [Fact]
    public void TryExecute_WhenBlockOversized_DoesNotConsumeItem()
    {
        int stock = 3;
        bool placedCalled = false;

        var (placed, problem) = FloatingShipPlacement.TryExecute(
            new Int3(70, 2, 2),
            existingShipCount: 0,
            existingShipCells: 0,
            pay: () => { stock--; return true; },
            placeAtOrigin: _ => { placedCalled = true; return true; });

        Assert.False(placed);
        Assert.NotNull(problem);
        Assert.Equal(3, stock);
        Assert.False(placedCalled);
    }

    [Fact]
    public void TryExecute_WhenValid_PaysOnceAndPlacesAtCenteredOrigin()
    {
        int stock = 2;
        Int3? placedOrigin = null;

        var (placed, problem) = FloatingShipPlacement.TryExecute(
            new Int3(4, 2, 2),
            existingShipCount: 0,
            existingShipCells: 0,
            pay: () => { stock--; return true; },
            placeAtOrigin: origin => { placedOrigin = origin; return true; });

        Assert.True(placed);
        Assert.Null(problem);
        Assert.Equal(1, stock);
        Assert.Equal(new Int3(30, 31, 31), placedOrigin);
    }
}
