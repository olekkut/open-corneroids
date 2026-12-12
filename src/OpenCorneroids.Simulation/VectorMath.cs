using System.Numerics;

namespace OpenCorneroids.Simulation;

/// <summary>Shared finite-vector checks used across simulation subsystems.</summary>
internal static class VectorMath
{
    public static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    public static Vector3 FiniteOrZero(Vector3 v) =>
        IsFinite(v) ? v : Vector3.Zero;
}
