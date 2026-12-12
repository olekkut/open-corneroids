// Ours: the original game has no audio; cue definitions and metadata are procedurally driven.

namespace OpenCorneroids.Simulation.Audio;

/// <summary>Volume bus category for mixing (<c>cl_volume_effects</c> vs <c>cl_volume_ui</c>).</summary>
public enum SoundCategory
{
    Effects = 0,
    Ui = 1,
}

/// <summary>Named gameplay and UI sound cues synthesized by <see cref="SoundBankSynth"/>.</summary>
public enum SoundCue
{
    HandWeaponShot = 0,
    ShipGunShot = 1,
    ScavengerBolt = 2,
    ProjectileImpact = 3,
    BlockBreak = 4,
    DrillLoop = 5,
    DrillTooWeak = 6,
    BlockPlace = 7,
    ItemPickup = 8,
    Craft = 9,
    ThrusterLoop = 10,
    DoorMove = 11,
    CreatureBite = 12,
    EggHatch = 13,
    PlayerDamage = 14,
    Heartbeat = 15,
    PlayerDeath = 16,
    UiClick = 17,
}

/// <summary>
/// Declarative playback metadata for a <see cref="SoundCue"/>: category, looping, 3D spatialization,
/// balanced relative gain, voice-stealing priority, and minimum retrigger interval.
/// </summary>
public sealed record SoundCueMetadata(
    SoundCue Cue,
    SoundCategory Category,
    bool IsLooping,
    bool IsPositional,
    float DefaultGain,
    int Priority,
    float MinRetriggerSeconds);

/// <summary>Catalog of metadata for every <see cref="SoundCue"/>. Zero-allocation indexed lookup.</summary>
public static class SoundCueCatalog
{
    static readonly SoundCueMetadata[] Table =
    [
        new(SoundCue.HandWeaponShot,   SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.80f, Priority: 70,  MinRetriggerSeconds: 0.040f),
        new(SoundCue.ShipGunShot,      SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.88f, Priority: 72,  MinRetriggerSeconds: 0.030f),
        new(SoundCue.ScavengerBolt,    SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.72f, Priority: 48,  MinRetriggerSeconds: 0.050f),
        new(SoundCue.ProjectileImpact, SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.68f, Priority: 30,  MinRetriggerSeconds: 0.035f),
        new(SoundCue.BlockBreak,       SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.82f, Priority: 60,  MinRetriggerSeconds: 0.030f),
        new(SoundCue.DrillLoop,        SoundCategory.Effects, IsLooping: true,  IsPositional: true,  DefaultGain: 0.58f, Priority: 55,  MinRetriggerSeconds: 0.000f),
        new(SoundCue.DrillTooWeak,     SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.62f, Priority: 45,  MinRetriggerSeconds: 0.140f),
        new(SoundCue.BlockPlace,       SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.76f, Priority: 55,  MinRetriggerSeconds: 0.035f),
        new(SoundCue.ItemPickup,       SoundCategory.Effects, IsLooping: false, IsPositional: false, DefaultGain: 0.66f, Priority: 52,  MinRetriggerSeconds: 0.045f),
        new(SoundCue.Craft,            SoundCategory.Effects, IsLooping: false, IsPositional: false, DefaultGain: 0.75f, Priority: 65,  MinRetriggerSeconds: 0.060f),
        new(SoundCue.ThrusterLoop,     SoundCategory.Effects, IsLooping: true,  IsPositional: true,  DefaultGain: 0.52f, Priority: 58,  MinRetriggerSeconds: 0.000f),
        new(SoundCue.DoorMove,         SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.70f, Priority: 60,  MinRetriggerSeconds: 0.100f),
        new(SoundCue.CreatureBite,     SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.82f, Priority: 68,  MinRetriggerSeconds: 0.120f),
        new(SoundCue.EggHatch,         SoundCategory.Effects, IsLooping: false, IsPositional: true,  DefaultGain: 0.80f, Priority: 62,  MinRetriggerSeconds: 0.080f),
        new(SoundCue.PlayerDamage,     SoundCategory.Effects, IsLooping: false, IsPositional: false, DefaultGain: 0.90f, Priority: 92,  MinRetriggerSeconds: 0.080f),
        new(SoundCue.Heartbeat,        SoundCategory.Effects, IsLooping: false, IsPositional: false, DefaultGain: 0.72f, Priority: 85,  MinRetriggerSeconds: 0.400f),
        new(SoundCue.PlayerDeath,      SoundCategory.Effects, IsLooping: false, IsPositional: false, DefaultGain: 0.95f, Priority: 100, MinRetriggerSeconds: 0.250f),
        new(SoundCue.UiClick,          SoundCategory.Ui,      IsLooping: false, IsPositional: false, DefaultGain: 0.55f, Priority: 80,  MinRetriggerSeconds: 0.025f),
    ];

    /// <summary>Total number of defined <see cref="SoundCue"/> values.</summary>
    public static int Count => Table.Length;

    /// <summary>All cue metadata entries ordered by <see cref="SoundCue"/> enum value.</summary>
    public static IReadOnlyList<SoundCueMetadata> All => Table;

    /// <summary>Returns metadata for <paramref name="cue"/>.</summary>
    public static SoundCueMetadata Get(SoundCue cue)
    {
        int index = (int)cue;
        if ((uint)index >= (uint)Table.Length)
            throw new ArgumentOutOfRangeException(nameof(cue), cue, "Unknown sound cue.");
        return Table[index];
    }
}

/// <summary>
/// Synthesized 16-bit mono PCM audio clip ready for upload to an audio backend.
/// </summary>
public sealed class PcmClip
{
    public PcmClip(short[] samples, int sampleRate, bool isLooping = false)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");

        Samples = samples;
        SampleRate = sampleRate;
        IsLooping = isLooping;

        int peak = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            int abs = samples[i] == short.MinValue ? short.MaxValue : Math.Abs(samples[i]);
            if (abs > peak)
                peak = abs;
        }
        PeakAmplitude = peak;
    }

    public short[] Samples { get; }

    public int SampleRate { get; }

    public bool IsLooping { get; }

    /// <summary>Clip length in seconds.</summary>
    public float DurationSeconds => Samples.Length / (float)SampleRate;

    /// <summary>Maximum absolute sample amplitude in [0, 32767].</summary>
    public int PeakAmplitude { get; }

    /// <summary>Serializes <see cref="Samples"/> as little-endian 16-bit mono PCM bytes.</summary>
    public byte[] ToPcm16Bytes() => AudioDsp.ToPcm16Bytes(Samples);
}
