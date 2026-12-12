using System.Numerics;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Tracks the per-frame view-bobbing offset applied at the end of a frame and undone at the start of the next frame.
/// Clearing the offset whenever camera orientation is overwritten directly (levelling, fixed-camera rotation, sitting,
/// standing up, death, respawn) prevents the next frame's undo pass from rotating the fresh orientation backward.
/// </summary>
public sealed class ViewBobState
{
    public const float StartSpeed = 4f;
    public const float FullSpeedSpan = 4f;
    public const float MaxRadians = 0.02f;

    public Vector2 Offset { get; private set; }

    public bool HasOffset => Offset != Vector2.Zero;

    /// <summary>
    /// Computes and stores this frame's bobbing offset for <paramref name="speed"/> (above 4 m/s, up to 0.02 rad at
    /// 8 m/s). Returns <see cref="Vector2.Zero"/> when bobbing is disabled, input is locked, or speed is at most 4 m/s.
    /// </summary>
    public Vector2 Apply(float speed, bool enabled, bool inputLocked, double randX, double randY)
    {
        if (!enabled || inputLocked || !float.IsFinite(speed)) return Vector2.Zero;
        float amount = MaxRadians * Math.Clamp((speed - StartSpeed) / FullSpeedSpan, 0f, 1f);
        if (amount <= 0f) return Vector2.Zero;
        Offset = new Vector2((float)(randX * 2.0 - 1.0), (float)(randY * 2.0 - 1.0)) * amount;
        return Offset;
    }

    /// <summary>Returns and clears the pending bobbing offset so the caller can rotate it back out.</summary>
    public bool TryConsumeUndo(out Vector2 offset)
    {
        if (Offset == Vector2.Zero)
        {
            offset = Vector2.Zero;
            return false;
        }
        offset = Offset;
        Offset = Vector2.Zero;
        return true;
    }

    /// <summary>Discards any pending bobbing offset because the camera orientation was overwritten directly.</summary>
    public void ResetOnExternalTransform() => Offset = Vector2.Zero;
}
