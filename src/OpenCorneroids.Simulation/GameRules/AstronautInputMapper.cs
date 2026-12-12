using System.Numerics;
using OpenCorneroids.Simulation.Physics;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Maps raw movement input and suit-power payment into <see cref="AstronautMotion.Input"/> so holding Boost
/// without enough suit power preserves <c>BoostHeld = true</c> while setting <c>Boost = false</c> (suppressing
/// forward key thrust, as in the original).
/// </summary>
public static class AstronautInputMapper
{
    public static AstronautMotion.Input Build(
        Vector3 keys,
        Vector3 forward,
        bool forwardHeld,
        bool boostHeld,
        Func<bool> tryPayBoost)
    {
        bool boost = boostHeld && tryPayBoost();
        return new AstronautMotion.Input(keys, forward, forwardHeld, boost, BoostHeld: boostHeld);
    }
}
