using System.Numerics;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Player;

/// <summary>HUD attitude and angular-rate readout for a piloted ship console.</summary>
public readonly record struct FlightAttitude(int Heading, float Pitch, float Roll, Vector3 TurnDegreesPerSecond);

/// <summary>
/// Pure seat-eye placement, standing-spot search, astronaut view-levelling, and pilot telemetry math.
/// </summary>
public static class PlayerSeatRules
{
    /// <summary>Default eye height above a console's centre along console up, metres.</summary>
    public const float SeatHeight = 0.9f;

    /// <summary>Fallback distance behind the console when there is no room directly above it, metres.</summary>
    public const float SeatBack = 1f;

    /// <summary>Last-resort eye height above the console's centre when other candidates are solid, metres.</summary>
    public const float SeatFallbackHeight = 0.55f;

    /// <summary>Clamp limit for levelled pitch in radians (just shy of straight up/down).</summary>
    public const float LevelPitchLimit = 1.55f;

    /// <summary>
    /// Finds the ship-local eye position for a seated pilot: <see cref="SeatHeight"/> above the console's centre, or
    /// the first non-solid fallback (behind at that height, straight behind, slightly above the centre).
    /// </summary>
    public static Vector3 FindSeatEye(Vector3 center, Vector3 frameUp, Vector3 frameBack, Func<Int3, bool> isSolid)
    {
        Span<Vector3> candidates =
        [
            center + frameUp * SeatHeight,
            center + frameBack * SeatBack + frameUp * SeatHeight,
            center + frameBack * SeatBack,
            center + frameUp * SeatFallbackHeight,
        ];
        foreach (var eye in candidates)
        {
            var cell = new Int3((int)MathF.Floor(eye.X), (int)MathF.Floor(eye.Y), (int)MathF.Floor(eye.Z));
            if (!isSolid(cell)) return eye;
        }
        return candidates[0];
    }

    /// <summary>
    /// Searches concentric distances (1..4 m in 0.5 m steps) around a console in priority order
    /// (up, back, right, left, forward, down) for the nearest free world-space standing eye spot. Falls back to 2 m
    /// above the console if every candidate overlaps geometry.
    /// </summary>
    public static Vector3 FindStandingEye(
        Vector3 center,
        Vector3 frameRight,
        Vector3 frameUp,
        Vector3 frameBack,
        float eyeHeight,
        Func<Vector3, Vector3> toGlobal,
        Func<Vector3, bool> isBlocked)
    {
        var lift = new Vector3(0, eyeHeight, 0);
        ReadOnlySpan<Vector3> directions = [frameUp, frameBack, frameRight, -frameRight, -frameBack, -frameUp];
        for (float distance = 1f; distance <= 4f; distance += 0.5f)
        {
            for (int i = 0; i < directions.Length; i++)
            {
                var eye = toGlobal(center + directions[i] * distance) + lift;
                if (!isBlocked(eye)) return eye;
            }
        }
        return toGlobal(center + frameUp * 2f) + lift;
    }

    /// <summary>Pitch and yaw (no roll) looking along <paramref name="forward"/>, matching mouse-look Euler angles.</summary>
    public static Vector3 LevelEuler(Vector3 forward)
    {
        float lenSq = forward.LengthSquared();
        if (!(lenSq > 0)) return Vector3.Zero;
        forward /= MathF.Sqrt(lenSq);
        return new Vector3(
            Math.Clamp(MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)), -LevelPitchLimit, LevelPitchLimit),
            MathF.Atan2(-forward.X, -forward.Z),
            0f);
    }

    /// <summary>
    /// Computes heading (0..359°), pitch, roll, and console-frame turn rates (°/s) from an orthonormal world-space
    /// console basis (columns <paramref name="basisX"/>, <paramref name="basisY"/>, <paramref name="basisZ"/>) and the
    /// ship's world angular velocity.
    /// </summary>
    public static FlightAttitude ComputeFlightAttitude(Vector3 basisX, Vector3 basisY, Vector3 basisZ, Vector3 angularVelocity)
    {
        const float radToDeg = 180f / MathF.PI;
        var forward = -basisZ;
        int heading = ((int)MathF.Round(MathF.Atan2(forward.X, -forward.Z) * radToDeg) % 360 + 360) % 360;
        float pitch = MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)) * radToDeg;
        float roll = MathF.Atan2(-basisX.Y, basisY.Y) * radToDeg;
        var spin = new Vector3(
            Vector3.Dot(basisX, angularVelocity),
            Vector3.Dot(basisY, angularVelocity),
            Vector3.Dot(basisZ, angularVelocity));
        var turn = new Vector3(spin.X, -spin.Y, -spin.Z) * radToDeg;
        return new FlightAttitude(heading, pitch, roll, turn);
    }

    /// <summary>Formats rounded degrees with a leading '+' for positive values, using invariant formatting.</summary>
    public static string FormatSignedDegrees(float degrees)
    {
        int whole = (int)MathF.Round(degrees);
        return whole > 0 ? FormattableString.Invariant($"+{whole}") : FormattableString.Invariant($"{whole}");
    }
}
