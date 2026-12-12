// Ours: unit tests for data-driven weapon and thruster sound profiles.

using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Audio;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.Audio;

public sealed class SoundProfilesTests
{
    [Fact]
    public void WeaponProfile_HigherDamageAndLargerSize_YieldLowerPitchAndLongerBody()
    {
        var lightPistol = WeaponSoundProfile.FromProjectile(damage: 2, width: 0.05f, length: 0.5f, reloadMs: 400, isShipGun: false);
        var assaultRifle = WeaponSoundProfile.FromProjectile(damage: 5, width: 0.05f, length: 1.0f, reloadMs: 400, isShipGun: false);
        var plasmaLauncher = WeaponSoundProfile.FromProjectile(damage: 15, width: 0.2f, length: 1.0f, reloadMs: 2000, isShipGun: false);
        var heavyCannon = WeaponSoundProfile.FromProjectile(damage: 20, width: 0.5f, length: 7.0f, reloadMs: 600, isShipGun: true);

        Assert.True(lightPistol.BasePitchHz > assaultRifle.BasePitchHz);
        Assert.True(assaultRifle.BasePitchHz > plasmaLauncher.BasePitchHz);
        Assert.True(plasmaLauncher.BasePitchHz > heavyCannon.BasePitchHz);

        Assert.True(lightPistol.DurationSeconds < plasmaLauncher.DurationSeconds);
        Assert.True(lightPistol.DurationSeconds < heavyCannon.DurationSeconds);

        Assert.True(heavyCannon.BodyWeight > lightPistol.BodyWeight);
        Assert.True(plasmaLauncher.Resonance > lightPistol.Resonance);
    }

    [Fact]
    public void WeaponProfile_FastReloadMinigun_IsTighterThanSlowWeapons()
    {
        var minigun = WeaponSoundProfile.PresetForProjectileId(2, reloadMs: 100, isShipGun: false);
        var rifle = WeaponSoundProfile.PresetForProjectileId(2, reloadMs: 200, isShipGun: false);
        var pistol = WeaponSoundProfile.PresetForProjectileId(1, reloadMs: 400, isShipGun: false);
        var plasma = WeaponSoundProfile.PresetForProjectileId(3, reloadMs: 2000, isShipGun: false);

        Assert.True(minigun.DurationSeconds < rifle.DurationSeconds);
        Assert.True(minigun.DurationSeconds <= 0.12f);
        Assert.True(pistol.DurationSeconds < plasma.DurationSeconds);
    }

    [Fact]
    public void WeaponProfile_ShipGunFlag_AddsWeightAndLowersPitch()
    {
        var hand = WeaponSoundProfile.FromProjectile(damage: 8, width: 0.2f, length: 3.0f, reloadMs: 300, isShipGun: false);
        var ship = WeaponSoundProfile.FromProjectile(damage: 8, width: 0.2f, length: 3.0f, reloadMs: 300, isShipGun: true);

        Assert.True(ship.BasePitchHz < hand.BasePitchHz);
        Assert.True(ship.BodyWeight > hand.BodyWeight);
        Assert.NotEqual(hand.VariantKey, ship.VariantKey);
    }

    [Fact]
    public void WeaponProfile_VariantKey_IsDeterministicForIdenticalStats()
    {
        var a = WeaponSoundProfile.FromProjectile(damage: 14, width: 0.2f, length: 5.0f, reloadMs: 300, isShipGun: true);
        var b = WeaponSoundProfile.FromProjectile(damage: 14, width: 0.2f, length: 5.0f, reloadMs: 300, isShipGun: true);

        Assert.Equal(a, b);
        Assert.Equal(a.VariantKey, b.VariantKey);
    }

    [Fact]
    public void WeaponProfile_InvalidOrExtremeInputs_ReturnFiniteClampedValues()
    {
        var p = WeaponSoundProfile.FromProjectile(
            damage: -50,
            width: float.NaN,
            length: float.PositiveInfinity,
            reloadMs: -10,
            isShipGun: false);

        Assert.True(float.IsFinite(p.BasePitchHz) && p.BasePitchHz > 0f);
        Assert.True(float.IsFinite(p.EndPitchHz) && p.EndPitchHz > 0f && p.EndPitchHz <= p.BasePitchHz);
        Assert.True(float.IsFinite(p.DurationSeconds) && p.DurationSeconds >= 0.075f);
        Assert.InRange(p.BodyWeight, 0f, 1f);
        Assert.InRange(p.Grit, 0f, 1f);
        Assert.InRange(p.Resonance, 0f, 1f);
        Assert.InRange(p.Gain, 0f, 1f);
    }

    [Fact]
    public void ThrusterProfile_HigherForce_YieldsStrongerGainAndLowerPitch()
    {
        // Vanilla forces: Weak Hydrogen 20, Standard Hydrogen 60, Powerful Hydrogen 160, Standard Ion 1200.
        var weak = ThrusterSoundProfile.FromForce(20f);
        var standard = ThrusterSoundProfile.FromForce(60f);
        var powerful = ThrusterSoundProfile.FromForce(160f);
        var ion = ThrusterSoundProfile.FromForce(1200f);

        Assert.True(weak.GainScale < standard.GainScale);
        Assert.True(standard.GainScale < powerful.GainScale);
        Assert.True(powerful.GainScale < ion.GainScale);

        Assert.True(weak.PitchScale > standard.PitchScale);
        Assert.True(standard.PitchScale > powerful.PitchScale);
        Assert.True(powerful.PitchScale > ion.PitchScale);

        Assert.True(weak.RumbleWeight < ion.RumbleWeight);
    }

    [Fact]
    public void ThrusterProfile_FromComponentAndThrottleScaling_BehaveCleanly()
    {
        var comp = new ThrusterComponent(Force: 160f, FlameLength: 2f, FlameOffset: Vector3.Zero);
        var profile = ThrusterSoundProfile.FromComponent(comp);

        Assert.Equal(0f, profile.EffectiveGain(0f));
        Assert.Equal(0f, profile.EffectiveGain(-1f));
        Assert.Equal(0f, profile.EffectiveGain(float.NaN));
        Assert.True(profile.EffectiveGain(0.25f) < profile.EffectiveGain(1.0f));
        Assert.Equal(profile.GainScale, profile.EffectiveGain(1.0f), 4);
        Assert.True(profile.EffectivePitch(0f) < profile.EffectivePitch(1f));

        var silent = ThrusterSoundProfile.FromForce(0f);
        Assert.Equal(0f, silent.GainScale);
        Assert.Equal(0f, silent.EffectiveGain(1f));

        var nan = ThrusterSoundProfile.FromForce(float.NaN);
        Assert.Equal(0f, nan.GainScale);
        Assert.True(float.IsFinite(nan.PitchScale));
    }
}
