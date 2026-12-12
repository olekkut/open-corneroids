// Ours: unit tests for procedural sound bank synthesis, determinism, peak safety, and loop continuity.

using System.Numerics;
using OpenCorneroids.Content;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Audio;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.Audio;

public sealed class SoundBankSynthTests
{
    public static IEnumerable<object[]> AllCues() =>
        Enum.GetValues<SoundCue>().Select(c => new object[] { c });

    [Fact]
    public void CatalogAndDefaultBank_CoverEveryDefinedSoundCue()
    {
        var enumValues = Enum.GetValues<SoundCue>();
        Assert.Equal(enumValues.Length, SoundCueCatalog.Count);
        Assert.Equal(enumValues.Length, SoundCueCatalog.All.Count);

        var bank = SoundBankSynth.SynthesizeDefaultBank();
        Assert.Equal(enumValues.Length, bank.Count);
        foreach (var cue in enumValues)
        {
            Assert.True(bank.ContainsKey(cue), $"Default bank missing {cue}");
            var meta = SoundCueCatalog.Get(cue);
            Assert.Equal(cue, meta.Cue);
            Assert.Equal(meta.IsLooping, bank[cue].IsLooping);
        }
    }

    [Theory]
    [MemberData(nameof(AllCues))]
    public void Synthesize_EveryCue_HasValidDurationAudiblePeakAndNoHardClipping(SoundCue cue)
    {
        var clip = SoundBankSynth.Synthesize(cue, seed: 4242u);

        Assert.Equal(AudioDsp.DefaultSampleRate, clip.SampleRate);
        Assert.NotEmpty(clip.Samples);

        (float minDur, float maxDur) = ExpectedDurationRange(cue);
        Assert.InRange(clip.DurationSeconds, minDur, maxDur);

        // Peak must be clearly audible and strictly within signed 16-bit full scale without rail flatlines.
        Assert.True(clip.PeakAmplitude >= 3000, $"{cue} peak {clip.PeakAmplitude} is too quiet");
        Assert.True(clip.PeakAmplitude <= short.MaxValue, $"{cue} peak {clip.PeakAmplitude} exceeded full scale");

        int consecutiveRail = 0;
        for (int i = 0; i < clip.Samples.Length; i++)
        {
            short s = clip.Samples[i];
            Assert.InRange(s, (short)-short.MaxValue, short.MaxValue);
            if (Math.Abs((int)s) >= short.MaxValue)
            {
                consecutiveRail++;
                Assert.True(consecutiveRail < 3, $"{cue} has hard-clipping flatline at sample {i}");
            }
            else
            {
                consecutiveRail = 0;
            }
        }

        byte[] bytes = clip.ToPcm16Bytes();
        Assert.Equal(clip.Samples.Length * 2, bytes.Length);
    }

    [Theory]
    [MemberData(nameof(AllCues))]
    public void Synthesize_EveryCue_IsByteForByteDeterministic(SoundCue cue)
    {
        var a = SoundBankSynth.Synthesize(cue, seed: 0x1234ABCDu);
        var b = SoundBankSynth.Synthesize(cue, seed: 0x1234ABCDu);

        Assert.Equal(a.Samples, b.Samples);
        Assert.Equal(a.ToPcm16Bytes(), b.ToPcm16Bytes());
    }

    [Fact]
    public void SynthesizeDefaultBank_IsDeterministicAcrossCalls()
    {
        var bankA = SoundBankSynth.SynthesizeDefaultBank(seed: 999u);
        var bankB = SoundBankSynth.SynthesizeDefaultBank(seed: 999u);

        foreach (var cue in Enum.GetValues<SoundCue>())
            Assert.Equal(bankA[cue].Samples, bankB[cue].Samples);
    }

    [Fact]
    public void DifferentSeeds_ProduceDistinctStochasticCues()
    {
        var breakA = SoundBankSynth.Synthesize(SoundCue.BlockBreak, seed: 1u);
        var breakB = SoundBankSynth.Synthesize(SoundCue.BlockBreak, seed: 2u);
        Assert.NotEqual(breakA.Samples, breakB.Samples);

        var thrusterA = SoundBankSynth.Synthesize(SoundCue.ThrusterLoop, seed: 10u);
        var thrusterB = SoundBankSynth.Synthesize(SoundCue.ThrusterLoop, seed: 20u);
        Assert.NotEqual(thrusterA.Samples, thrusterB.Samples);
    }

    [Theory]
    [InlineData(SoundCue.DrillLoop)]
    [InlineData(SoundCue.ThrusterLoop)]
    public void LoopingCues_HaveSeamlessBoundaryContinuity(SoundCue cue)
    {
        var clip = SoundBankSynth.Synthesize(cue, seed: 0xCAFEu);
        Assert.True(clip.IsLooping);
        Assert.True(clip.Samples.Length > 1000);

        int boundaryJump = Math.Abs(clip.Samples[^1] - clip.Samples[0]);
        double maxAllowedJump = clip.PeakAmplitude * 0.15;
        Assert.True(boundaryJump <= maxAllowedJump,
            $"{cue} loop boundary jump {boundaryJump} exceeded 15% of peak {clip.PeakAmplitude} ({maxAllowedJump:F0})");
    }

    [Theory]
    [InlineData(20f)]
    [InlineData(60f)]
    [InlineData(160f)]
    [InlineData(1200f)]
    public void SynthesizeThrusterLoop_AllVanillaForces_AreSeamlessAndAudible(float force)
    {
        var profile = ThrusterSoundProfile.FromForce(force);
        var clip = SoundBankSynth.SynthesizeThrusterLoop(profile, seed: 555u);

        Assert.True(clip.IsLooping);
        Assert.True(clip.PeakAmplitude >= 3000 && clip.PeakAmplitude <= short.MaxValue);

        int boundaryJump = Math.Abs(clip.Samples[^1] - clip.Samples[0]);
        Assert.True(boundaryJump <= clip.PeakAmplitude * 0.15,
            $"Thruster force {force} loop jump {boundaryJump} too large for peak {clip.PeakAmplitude}");
    }

    [Fact]
    public void SynthesizeWeaponShot_CoversAllVanillaPresetsAndScalesBodyWithProjectileWeight()
    {
        var pistol = WeaponSoundProfile.PresetForProjectileId(1, reloadMs: 400, isShipGun: false);
        var minigun = WeaponSoundProfile.PresetForProjectileId(2, reloadMs: 100, isShipGun: false);
        var plasma = WeaponSoundProfile.PresetForProjectileId(3, reloadMs: 2000, isShipGun: false);
        var heavyCannon = WeaponSoundProfile.PresetForProjectileId(6, reloadMs: 600, isShipGun: true);
        var fallback = WeaponSoundProfile.PresetForProjectileId(999, reloadMs: 300, isShipGun: false);

        var pistolClip = SoundBankSynth.SynthesizeWeaponShot(pistol, seed: 7u);
        var minigunClip = SoundBankSynth.SynthesizeWeaponShot(minigun, seed: 7u);
        var plasmaClip = SoundBankSynth.SynthesizeWeaponShot(plasma, seed: 7u);
        var cannonClip = SoundBankSynth.SynthesizeWeaponShot(heavyCannon, seed: 7u);
        var fallbackClip = SoundBankSynth.SynthesizeWeaponShot(fallback, seed: 7u);

        foreach (var clip in new[] { pistolClip, minigunClip, plasmaClip, cannonClip, fallbackClip })
        {
            Assert.False(clip.IsLooping);
            Assert.True(clip.PeakAmplitude >= 3000 && clip.PeakAmplitude <= short.MaxValue);
        }

        // Rapid minigun stays tighter than pistol; heavy plasma and ship cannon have longer body than pistol.
        Assert.True(minigunClip.DurationSeconds < pistolClip.DurationSeconds);
        Assert.True(plasmaClip.DurationSeconds > pistolClip.DurationSeconds);
        Assert.True(cannonClip.DurationSeconds > pistolClip.DurationSeconds);

        // Zero-crossing rate confirms heavy cannon has lower dominant pitch than light pistol.
        float pistolZcr = ZeroCrossingRate(pistolClip.Samples, pistolClip.SampleRate);
        float cannonZcr = ZeroCrossingRate(cannonClip.Samples, cannonClip.SampleRate);
        Assert.True(cannonZcr < pistolZcr,
            $"Expected heavy ship cannon ZCR ({cannonZcr:F1} Hz) < light pistol ZCR ({pistolZcr:F1} Hz)");
    }

    [Fact]
    public void SynthesizeWeaponShot_FromProjectileDef_IsDeterministic()
    {
        var projDef = new ProjectileDef(
            ProjectileId: 5,
            Color: new Rgb8(0, 192, 0),
            Damage: 14,
            LifetimeMs: 3000,
            RicochetAngle: 0f,
            Speed: 100f,
            Size: new Vector3(0.2f, 5.0f, 0.2f),
            Line: null);

        var profile = WeaponSoundProfile.FromProjectile(projDef, reloadMs: 300, isShipGun: true);
        var clipA = SoundBankSynth.SynthesizeWeaponShot(profile, seed: 101u);
        var clipB = SoundBankSynth.SynthesizeWeaponShot(profile, seed: 101u);

        Assert.Equal(clipA.Samples, clipB.Samples);
        Assert.True(clipA.PeakAmplitude >= 3000);
    }

    [Fact]
    public void Synthesize_CustomSampleRate_PreservesDuration()
    {
        var clip22k = SoundBankSynth.Synthesize(SoundCue.DoorMove, seed: 1u, sampleRate: 22050);
        var clip44k = SoundBankSynth.Synthesize(SoundCue.DoorMove, seed: 1u, sampleRate: 44100);

        Assert.Equal(44100, clip44k.SampleRate);
        Assert.InRange(clip44k.DurationSeconds, clip22k.DurationSeconds - 0.01f, clip22k.DurationSeconds + 0.01f);
        Assert.True(clip44k.Samples.Length > clip22k.Samples.Length * 1.9);
    }

    static (float Min, float Max) ExpectedDurationRange(SoundCue cue) => cue switch
    {
        SoundCue.HandWeaponShot => (0.07f, 0.25f),
        SoundCue.ShipGunShot => (0.12f, 0.45f),
        SoundCue.ScavengerBolt => (0.12f, 0.30f),
        SoundCue.ProjectileImpact => (0.06f, 0.22f),
        SoundCue.BlockBreak => (0.20f, 0.45f),
        SoundCue.DrillLoop => (0.30f, 0.80f),
        SoundCue.DrillTooWeak => (0.10f, 0.28f),
        SoundCue.BlockPlace => (0.07f, 0.22f),
        SoundCue.ItemPickup => (0.10f, 0.30f),
        SoundCue.Craft => (0.20f, 0.45f),
        SoundCue.ThrusterLoop => (0.75f, 1.25f),
        SoundCue.DoorMove => (0.45f, 0.55f),
        SoundCue.CreatureBite => (0.15f, 0.35f),
        SoundCue.EggHatch => (0.35f, 0.65f),
        SoundCue.PlayerDamage => (0.18f, 0.38f),
        SoundCue.Heartbeat => (0.75f, 1.15f),
        SoundCue.PlayerDeath => (0.65f, 1.10f),
        SoundCue.UiClick => (0.02f, 0.09f),
        _ => (0.02f, 2.0f),
    };

    static float ZeroCrossingRate(short[] samples, int sampleRate)
    {
        int crossings = 0;
        for (int i = 1; i < samples.Length; i++)
        {
            if ((samples[i - 1] < 0 && samples[i] >= 0) || (samples[i - 1] >= 0 && samples[i] < 0))
                crossings++;
        }
        return crossings * 0.5f * sampleRate / samples.Length;
    }
}
