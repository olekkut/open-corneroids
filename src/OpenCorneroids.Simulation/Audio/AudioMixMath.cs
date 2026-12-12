// Ours: pure volume mixing, decibel conversion, and 3D distance roll-off helpers (Godot-free).

namespace OpenCorneroids.Simulation.Audio;

/// <summary>
/// Pure mixing math for converting user settings (<c>cl_sound</c>, <c>cl_volume</c>, category volumes)
/// and per-cue gains into finite linear gain and decibel values.
/// </summary>
public static class AudioMixMath
{
    /// <summary>Decibel floor returned for silent or non-positive linear gains.</summary>
    public const float SilentDb = -80f;

    /// <summary>Upper clamp for per-cue linear gain multipliers.</summary>
    public const float MaxCueGain = 2.0f;

    /// <summary>
    /// Computes effective linear gain from sound enable toggle, master volume [0..1], category volume [0..1],
    /// and cue-specific gain [0..2]. Non-finite or non-positive inputs safely resolve to 0.
    /// </summary>
    public static float EffectiveGain(bool enabled, float master, float category, float cueGain = 1.0f)
    {
        if (!enabled)
            return 0f;
        if (!float.IsFinite(master) || !float.IsFinite(category) || !float.IsFinite(cueGain))
            return 0f;
        if (master <= 0f || category <= 0f || cueGain <= 0f)
            return 0f;

        float m = Math.Clamp(master, 0f, 1f);
        float c = Math.Clamp(category, 0f, 1f);
        float g = Math.Clamp(cueGain, 0f, MaxCueGain);
        return m * c * g;
    }

    /// <summary>
    /// Converts a linear gain to decibels, returning <see cref="SilentDb"/> (-80 dB) when <paramref name="linear"/>
    /// is &lt;= 0, non-finite, or quieter than the -80 dB floor. Always returns a finite value.
    /// </summary>
    public static float GainToDb(float linear)
    {
        if (!float.IsFinite(linear) || linear <= 0f)
            return SilentDb;
        float db = 20f * MathF.Log10(linear);
        return float.IsFinite(db) ? MathF.Max(SilentDb, db) : SilentDb;
    }

    /// <summary>Converts decibels back to linear gain, returning 0 at or below <see cref="SilentDb"/>.</summary>
    public static float DbToGain(float db)
    {
        if (!float.IsFinite(db) || db <= SilentDb)
            return 0f;
        return MathF.Pow(10f, db / 20f);
    }

    /// <summary>Convenience combination of <see cref="EffectiveGain"/> and <see cref="GainToDb"/>.</summary>
    public static float EffectiveDb(bool enabled, float master, float category, float cueGain = 1.0f) =>
        GainToDb(EffectiveGain(enabled, master, category, cueGain));

    /// <summary>
    /// Smooth inverse-distance loudness estimate in [0, 1] for 3D voice-stealing priority comparisons.
    /// Returns 1 within <paramref name="referenceDistance"/> and 0 at or beyond <paramref name="maxDistance"/>.
    /// </summary>
    public static float DistanceAttenuation(float distance, float referenceDistance = 4f, float maxDistance = 80f)
    {
        if (!float.IsFinite(distance) || distance < 0f)
            return 0f;
        float refDist = float.IsFinite(referenceDistance) && referenceDistance > 0.01f ? referenceDistance : 1f;
        float maxDist = float.IsFinite(maxDistance) && maxDistance > refDist ? maxDistance : refDist + 1f;

        if (distance <= refDist)
            return 1f;
        if (distance >= maxDist)
            return 0f;

        // Inverse-distance roll-off smoothly tapered to exact 0 at maxDist.
        float inv = refDist / distance;
        float fade = 1f - (distance - refDist) / (maxDist - refDist);
        return Math.Clamp(inv * fade, 0f, 1f);
    }
}
