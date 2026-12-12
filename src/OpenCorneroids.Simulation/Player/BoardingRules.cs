using System.Numerics;
using OpenCorneroids.Simulation.Physics;

namespace OpenCorneroids.Simulation.Player;

/// <summary>
/// Pure boarding and unboarding hysteresis rules for ships: the player boards a ship when its blocks come within
/// <see cref="BoardReach"/> (2.5 body radii) and leaves it once its blocks are beyond <see cref="LeaveReach"/>
/// (5 body radii), handing off the ship's point velocity so motion stays seamless.
/// </summary>
public static class BoardingRules
{
    /// <summary>The player boards a ship when its blocks come within this distance of the eye: 2.5 body radii.</summary>
    public const float BoardReach = 2.5f * RiderCollision.BodyRadius;

    /// <summary>The player leaves a boarded ship once its blocks are farther than this from the eye: 5 body radii.</summary>
    public const float LeaveReach = 5f * RiderCollision.BodyRadius;

    /// <summary>Extra bounding-sphere culling margin in metres before detailed voxel-touch checks.</summary>
    public const float SphereCullMargin = 1f;

    /// <summary>True when the player is currently riding a ship whose blocks are no longer within <see cref="LeaveReach"/>.</summary>
    public static bool ShouldLeaveShip(bool riding, bool touchesWithinLeaveReach) => riding && !touchesWithinLeaveReach;

    /// <summary>Broad-phase sphere test before checking individual blocks within <see cref="BoardReach"/>.</summary>
    public static bool IsWithinBoardSphere(Vector3 eye, Vector3 shipCenter, float shipRadius)
    {
        float maxDistance = shipRadius + BoardReach + SphereCullMargin;
        return Vector3.DistanceSquared(eye, shipCenter) <= maxDistance * maxDistance;
    }

    /// <summary>
    /// Returns the index of the first ship whose blocks come within <see cref="BoardReach"/> of <paramref name="eye"/>,
    /// or -1 when none qualifies.
    /// </summary>
    public static int FindBoardCandidate(
        int shipCount,
        Vector3 eye,
        Func<int, (Vector3 Center, float Radius)> extentAt,
        Func<int, float, bool> touchesAt)
    {
        for (int i = 0; i < shipCount; i++)
        {
            var (center, radius) = extentAt(i);
            if (!IsWithinBoardSphere(eye, center, radius)) continue;
            if (touchesAt(i, BoardReach)) return i;
        }
        return -1;
    }

    /// <summary>The player's velocity in world space: their relative velocity plus the ridden ship's point velocity.</summary>
    public static Vector3 WorldVelocity(Vector3 relativeVelocity, bool riding, Vector3 shipPointVelocity) =>
        riding ? relativeVelocity + shipPointVelocity : relativeVelocity;

    /// <summary>World velocity restored when stepping off or losing a ridden ship.</summary>
    public static Vector3 VelocityOnLeave(Vector3 relativeVelocity, Vector3 shipPointVelocity) =>
        relativeVelocity + shipPointVelocity;
}
