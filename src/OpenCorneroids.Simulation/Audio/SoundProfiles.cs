// Ours: the original game has no audio; profiles map original itemset stats (damage, projectile size, reload time,
// thruster force) to procedural synthesis and playback parameters.

using OpenCorneroids.Content.Itemsets;

namespace OpenCorneroids.Simulation.Audio;

/// <summary>
/// Data-driven synthesis parameters for hand weapons and ship cannons, derived from projectile damage, dimensions,
/// reload cadence, and mount type. Heavier/larger projectiles produce deeper pitch and weightier low-end body;
/// fast-firing weapons produce tighter, crisper transients.
/// </summary>
public readonly record struct WeaponSoundProfile(
    float BasePitchHz,
    float EndPitchHz,
    float DurationSeconds,
    float BodyWeight,
    float Grit,
    float Resonance,
    float Gain,
    bool IsShipGun,
    int VariantKey)
{
    /// <summary>
    /// Computes a synthesis profile from raw projectile and weapon statistics.
    /// </summary>
    /// <param name="damage">Projectile damage (clamped &gt;= 1).</param>
    /// <param name="width">Projectile cross-section width in world units (clamped &gt;= 0.01).</param>
    /// <param name="length">Projectile bolt length in world units (clamped &gt;= 0.1).</param>
    /// <param name="reloadMs">Weapon reload interval in milliseconds (clamped &gt;= 50, as in the original).</param>
    /// <param name="isShipGun">True for mounted ship cannons (adds heavier low-end hull body).</param>
    public static WeaponSoundProfile FromProjectile(int damage, float width, float length, int reloadMs, bool isShipGun)
    {
        float safeDamage = Math.Max(1, damage);
        float safeWidth = float.IsFinite(width) ? Math.Clamp(width, 0.01f, 10f) : 0.05f;
        float safeLength = float.IsFinite(length) ? Math.Clamp(length, 0.1f, 50f) : 0.5f;
        int safeReload = Math.Clamp(reloadMs <= 0 ? WeaponComponent.DefaultReloadMs : reloadMs, WeaponComponent.MinReloadMs, 10_000);

        float damageFactor = MathF.Log2(1f + safeDamage);
        float sizeFactor = MathF.Log2(1f + safeWidth * 10f) * 0.55f + MathF.Log2(1f + safeLength) * 0.45f;

        // Weight spans roughly 0.10 (light pistol) through 0.50 (heavy plasma) up to ~0.95-1.0 (heavy ship cannons).
        float rawWeight = (damageFactor - 1.0f) * 0.12f
            + (sizeFactor - 0.4f) * 0.15f
            + (isShipGun ? 0.16f : 0f);
        float weight = Math.Clamp(rawWeight, 0f, 1f);

        // Rapid-fire weapons (e.g. 100 ms minigun, 150 ms SMG) stay crisp and tight so consecutive shots stay distinct.
        float reloadTightness = Math.Clamp((250f - safeReload) / 150f, 0f, 1f);
        float slowCharge = Math.Clamp((safeReload - 500f) / 1500f, 0f, 1f);

        float basePitchHz = 900f * MathF.Pow(0.21f, weight) * (1f + 0.12f * reloadTightness);
        basePitchHz = Math.Clamp(basePitchHz, 120f, 1400f);

        float endPitchHz = basePitchHz * (0.28f - 0.10f * weight);
        endPitchHz = Math.Clamp(endPitchHz, 32f, basePitchHz * 0.65f);

        float duration = 0.115f + 0.22f * weight + 0.055f * slowCharge;
        if (reloadTightness > 0f)
        {
            float rapidCap = 0.095f + 0.065f * (1f - reloadTightness) + 0.045f * weight;
            duration = MathF.Min(duration, rapidCap);
        }
        duration = Math.Clamp(duration, 0.075f, 0.45f);

        float bodyWeight = Math.Clamp(0.20f + 0.68f * weight + (isShipGun ? 0.12f : 0f), 0f, 1f);
        float grit = Math.Clamp(0.28f + 0.32f * (1f - weight) + 0.22f * reloadTightness, 0.15f, 1f);
        float resonance = Math.Clamp(0.18f + 0.45f * slowCharge + 0.25f * weight, 0.1f, 1f);
        float gain = Math.Clamp(0.68f + 0.24f * weight + (isShipGun ? 0.05f : 0f), 0.55f, 1f);

        // Deterministic quantized cache key so callers can reuse pre-synthesized clips with zero per-shot allocations.
        int qPitch = (int)MathF.Round(basePitchHz / 10f);
        int qDur = (int)MathF.Round(duration * 100f);
        int qBody = (int)MathF.Round(bodyWeight * 20f);
        int qRes = (int)MathF.Round(resonance * 20f);
        int variantKey = ComputeVariantKey(qPitch, qDur, qBody, qRes, isShipGun);

        return new WeaponSoundProfile(
            basePitchHz,
            endPitchHz,
            duration,
            bodyWeight,
            grit,
            resonance,
            gain,
            isShipGun,
            variantKey);
    }

    /// <summary>Computes a synthesis profile directly from a parsed <see cref="ProjectileDef"/>.</summary>
    public static WeaponSoundProfile FromProjectile(ProjectileDef projectile, int reloadMs, bool isShipGun)
    {
        ArgumentNullException.ThrowIfNull(projectile);
        float width = MathF.Max(projectile.Size.X, projectile.Size.Z);
        float length = projectile.Size.Y;
        return FromProjectile(projectile.Damage, width, length, reloadMs, isShipGun);
    }

    /// <summary>
    /// Discrete preset matching the default itemset projectile definitions (1..6), with a safe fallback for mod IDs.
    /// Numbers come from the default itemset (as in the original).
    /// </summary>
    public static WeaponSoundProfile PresetForProjectileId(int projectileId, int reloadMs = 300, bool isShipGun = false) =>
        projectileId switch
        {
            1 => FromProjectile(damage: 2,  width: 0.05f, length: 0.5f, reloadMs, isShipGun),
            2 => FromProjectile(damage: 5,  width: 0.05f, length: 1.0f, reloadMs, isShipGun),
            3 => FromProjectile(damage: 15, width: 0.20f, length: 1.0f, reloadMs, isShipGun),
            4 => FromProjectile(damage: 8,  width: 0.20f, length: 3.0f, reloadMs, isShipGun),
            5 => FromProjectile(damage: 14, width: 0.20f, length: 5.0f, reloadMs, isShipGun),
            6 => FromProjectile(damage: 20, width: 0.50f, length: 7.0f, reloadMs, isShipGun),
            _ => FromProjectile(damage: 5,  width: 0.10f, length: 1.0f, reloadMs, isShipGun),
        };

    /// <summary>Profile for the scavenger enemy bolt (damage 5, speed 20, as in the original).</summary>
    public static WeaponSoundProfile ForScavengerBolt() =>
        FromProjectile(damage: 5, width: 0.15f, length: 0.6f, reloadMs: 600, isShipGun: false);

    static int ComputeVariantKey(int qPitch, int qDur, int qBody, int qRes, bool isShipGun)
    {
        unchecked
        {
            uint h = 2166136261u;
            h = (h ^ (uint)qPitch) * 16777619u;
            h = (h ^ (uint)qDur) * 16777619u;
            h = (h ^ (uint)qBody) * 16777619u;
            h = (h ^ (uint)qRes) * 16777619u;
            h = (h ^ (isShipGun ? 1u : 0u)) * 16777619u;
            return (int)h;
        }
    }
}

/// <summary>
/// Data-driven thruster audio scaling derived from <see cref="ThrusterComponent.Force"/>.
/// Stronger thrusters (from weak hydrogen 20 through powerful hydrogen 160 to ion 1200) produce deeper rumble
/// pitch and higher linear gain.
/// </summary>
public readonly record struct ThrusterSoundProfile(
    float Force,
    float PitchScale,
    float GainScale,
    float RumbleWeight)
{
    /// <summary>
    /// Derives playback pitch and gain scaling from raw thruster force.
    /// Non-positive or non-finite force returns a silent idle profile.
    /// </summary>
    public static ThrusterSoundProfile FromForce(float force)
    {
        if (!float.IsFinite(force) || force <= 0f)
            return new ThrusterSoundProfile(0f, 1.0f, 0f, 0f);

        // Logarithmic mapping spans weak hydrogen (20), standard (60), powerful (160), and ion (1200) cleanly.
        float normalized = Math.Clamp(MathF.Log10(MathF.Max(1f, force) / 10f) / 2.2f, 0f, 1f);

        float pitchScale = 1.24f - 0.58f * normalized;
        float gainScale = 0.48f + 0.52f * normalized;
        float rumbleWeight = 0.20f + 0.80f * normalized;

        return new ThrusterSoundProfile(force, pitchScale, gainScale, rumbleWeight);
    }

    /// <summary>Derives playback scaling directly from a <see cref="ThrusterComponent"/>.</summary>
    public static ThrusterSoundProfile FromComponent(ThrusterComponent thruster)
    {
        ArgumentNullException.ThrowIfNull(thruster);
        return FromForce(thruster.Force);
    }

    /// <summary>Effective linear gain at a given normalized throttle in [0, 1].</summary>
    public float EffectiveGain(float throttle)
    {
        if (!float.IsFinite(throttle) || throttle <= 0f || GainScale <= 0f)
            return 0f;
        float t = Math.Clamp(throttle, 0f, 1f);
        return GainScale * MathF.Sqrt(t);
    }

    /// <summary>Effective playback pitch multiplier at a given normalized throttle in [0, 1].</summary>
    public float EffectivePitch(float throttle)
    {
        float t = float.IsFinite(throttle) ? Math.Clamp(throttle, 0f, 1f) : 0f;
        return PitchScale * (0.85f + 0.15f * t);
    }
}
