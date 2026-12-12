using System.Numerics;

namespace OpenCorneroids.Simulation.Physics;

/// <summary>Shared grid-collision helpers used by <see cref="GridSweep"/> and <see cref="RiderCollision"/>.</summary>
internal static class GridShapeHelpers
{
    /// <summary>The six axis directions of a grid, in the order that wins ties: up first.</summary>
    public static readonly Vector3[] AxisDirections =
        [Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ];

    /// <summary>Takes the motion along the grid's <paramref name="localAxis"/> out of the velocity.</summary>
    public static void Stop(IGridShape grid, Vector3 localAxis, ref Vector3 velocity)
    {
        var axis = Vector3.Normalize(Vector3.TransformNormal(localAxis, grid.ToWorld));
        velocity -= axis * Vector3.Dot(velocity, axis);
    }

    /// <summary>Whether <paramref name="point"/> lies within <paramref name="grid"/>'s extent sphere plus
    /// <paramref name="margin"/> and <paramref name="extra"/>.</summary>
    public static bool Near(IGridShape grid, Vector3 point, float margin, float extra)
    {
        var (center, radius) = grid.Extent;
        if (float.IsPositiveInfinity(radius)) return true;
        float reach = radius + margin + extra;
        return Vector3.DistanceSquared(center, point) <= reach * reach;
    }

    /// <summary>Grid <paramref name="index"/>: the world first, then the ships in order.</summary>
    public static IGridShape Grid(int index, IGridShape world, IReadOnlyList<IGridShape> ships) =>
        index == 0 ? world : ships[index - 1];
}
