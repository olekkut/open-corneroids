// Ours: unit tests for pure audio mixing math and zero-allocation voice pool policy.

using OpenCorneroids.Simulation.Audio;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.Audio;

public sealed class AudioMixAndVoicePoolTests
{
    [Fact]
    public void EffectiveGain_RespectsMuteVolumesClampingAndNonFiniteInputs()
    {
        Assert.Equal(0f, AudioMixMath.EffectiveGain(enabled: false, master: 0.8f, category: 1.0f, cueGain: 1.0f));
        Assert.Equal(0f, AudioMixMath.EffectiveGain(enabled: true, master: 0f, category: 1.0f, cueGain: 1.0f));
        Assert.Equal(0f, AudioMixMath.EffectiveGain(enabled: true, master: 0.8f, category: 0f, cueGain: 1.0f));
        Assert.Equal(0f, AudioMixMath.EffectiveGain(enabled: true, master: 0.8f, category: 1.0f, cueGain: 0f));
        Assert.Equal(0f, AudioMixMath.EffectiveGain(enabled: true, master: float.NaN, category: 1.0f, cueGain: 1.0f));
        Assert.Equal(0f, AudioMixMath.EffectiveGain(enabled: true, master: 0.8f, category: -0.5f, cueGain: 1.0f));

        Assert.Equal(0.4f, AudioMixMath.EffectiveGain(enabled: true, master: 0.8f, category: 0.5f, cueGain: 1.0f), 5);
        Assert.Equal(0.64f, AudioMixMath.EffectiveGain(enabled: true, master: 0.8f, category: 1.0f, cueGain: 0.8f), 5);
        // Master & category clamp to 1.0; cue gain clamps to MaxCueGain.
        Assert.Equal(AudioMixMath.MaxCueGain, AudioMixMath.EffectiveGain(enabled: true, master: 5f, category: 5f, cueGain: 99f), 5);
    }

    [Fact]
    public void GainToDb_AndDbToGain_AreFiniteWithSilentFloor()
    {
        Assert.Equal(AudioMixMath.SilentDb, AudioMixMath.GainToDb(0f));
        Assert.Equal(AudioMixMath.SilentDb, AudioMixMath.GainToDb(-1f));
        Assert.Equal(AudioMixMath.SilentDb, AudioMixMath.GainToDb(float.NaN));
        Assert.Equal(AudioMixMath.SilentDb, AudioMixMath.GainToDb(float.PositiveInfinity));
        Assert.Equal(AudioMixMath.SilentDb, AudioMixMath.GainToDb(1e-9f));

        Assert.Equal(0f, AudioMixMath.GainToDb(1.0f), 4);
        Assert.InRange(AudioMixMath.GainToDb(0.5f), -6.05f, -5.99f);
        Assert.InRange(AudioMixMath.GainToDb(0.8f), -1.96f, -1.92f);

        Assert.Equal(0f, AudioMixMath.DbToGain(AudioMixMath.SilentDb));
        Assert.Equal(0f, AudioMixMath.DbToGain(-120f));
        Assert.Equal(0.5f, AudioMixMath.DbToGain(AudioMixMath.GainToDb(0.5f)), 4);

        Assert.Equal(AudioMixMath.SilentDb, AudioMixMath.EffectiveDb(enabled: false, master: 0.8f, category: 1.0f));
        Assert.True(float.IsFinite(AudioMixMath.EffectiveDb(enabled: true, master: 0.8f, category: 1.0f, cueGain: 0.8f)));
    }

    [Fact]
    public void DistanceAttenuation_RollsOffMonotonicallyToZero()
    {
        Assert.Equal(1f, AudioMixMath.DistanceAttenuation(0f, referenceDistance: 4f, maxDistance: 80f));
        Assert.Equal(1f, AudioMixMath.DistanceAttenuation(4f, referenceDistance: 4f, maxDistance: 80f));
        Assert.Equal(0f, AudioMixMath.DistanceAttenuation(80f, referenceDistance: 4f, maxDistance: 80f));
        Assert.Equal(0f, AudioMixMath.DistanceAttenuation(200f, referenceDistance: 4f, maxDistance: 80f));
        Assert.Equal(0f, AudioMixMath.DistanceAttenuation(float.NaN));

        float near = AudioMixMath.DistanceAttenuation(8f, 4f, 80f);
        float mid = AudioMixMath.DistanceAttenuation(25f, 4f, 80f);
        float far = AudioMixMath.DistanceAttenuation(60f, 4f, 80f);
        Assert.True(near > mid && mid > far && far > 0f);
    }

    [Fact]
    public void VoicePool_EnforcesMaxVoicesAndStealsLowerPriorityFirst()
    {
        var pool = new VoicePoolPolicy(maxVoices: 3);

        // Fill pool with 1 high-priority damage sound and 2 low-priority impacts.
        var dmg = pool.TryAcquire(new VoiceRequest(SoundCue.PlayerDamage, NowSeconds: 1.0, DurationSeconds: 1.0f, Priority: 92, PerceivedGain: 0.9f, MinRetriggerSeconds: 0f));
        var imp1 = pool.TryAcquire(new VoiceRequest(SoundCue.ProjectileImpact, NowSeconds: 1.0, DurationSeconds: 1.0f, Priority: 30, PerceivedGain: 0.8f, MinRetriggerSeconds: 0f));
        var imp2 = pool.TryAcquire(new VoiceRequest(SoundCue.ProjectileImpact, NowSeconds: 1.1, DurationSeconds: 1.0f, Priority: 30, PerceivedGain: 0.2f, MinRetriggerSeconds: 0f));

        Assert.Equal(VoiceAcquireStatus.Allocated, dmg.Status);
        Assert.Equal(VoiceAcquireStatus.Allocated, imp1.Status);
        Assert.Equal(VoiceAcquireStatus.Allocated, imp2.Status);
        Assert.Equal(3, pool.ActiveCount);

        // Incoming weapon shot (priority 70) must steal the quietest low-priority impact (imp2).
        var shot = pool.TryAcquire(new VoiceRequest(SoundCue.HandWeaponShot, NowSeconds: 1.2, DurationSeconds: 0.5f, Priority: 70, PerceivedGain: 0.8f, MinRetriggerSeconds: 0f));
        Assert.Equal(VoiceAcquireStatus.Stolen, shot.Status);
        Assert.Equal(imp2.SlotIndex, shot.SlotIndex);
        Assert.Equal(SoundCue.ProjectileImpact, shot.EvictedCue);
        Assert.Equal(3, pool.ActiveCount);
        Assert.True(pool.IsActive(dmg.SlotIndex, dmg.Generation));
        Assert.False(pool.IsActive(imp2.SlotIndex, imp2.Generation));

        // Stale release of stolen imp2 must NOT kill the new weapon shot occupying that slot.
        Assert.False(pool.Release(imp2.SlotIndex, imp2.Generation));
        Assert.True(pool.IsActive(shot.SlotIndex, shot.Generation));
    }

    [Fact]
    public void VoicePool_RejectsLowerPriorityWhenAllSlotsAreHigherPriority()
    {
        var pool = new VoicePoolPolicy(maxVoices: 2);
        var a = pool.TryAcquire(new VoiceRequest(SoundCue.PlayerDeath, 1.0, 2.0f, Priority: 100, PerceivedGain: 1.0f, MinRetriggerSeconds: 0f));
        var b = pool.TryAcquire(new VoiceRequest(SoundCue.PlayerDamage, 1.0, 2.0f, Priority: 92, PerceivedGain: 0.9f, MinRetriggerSeconds: 0f));
        Assert.True(a.Acquired && b.Acquired);

        var low = pool.TryAcquire(new VoiceRequest(SoundCue.ProjectileImpact, 1.1, 0.2f, Priority: 30, PerceivedGain: 1.0f, MinRetriggerSeconds: 0f));
        Assert.Equal(VoiceAcquireStatus.Rejected, low.Status);
        Assert.False(low.Acquired);
        Assert.True(pool.IsActive(a.SlotIndex, a.Generation));
        Assert.True(pool.IsActive(b.SlotIndex, b.Generation));
    }

    [Fact]
    public void VoicePool_StealsOldestWhenPriorityAndGainAreEqual()
    {
        var pool = new VoicePoolPolicy(maxVoices: 2);
        var first = pool.TryAcquire(new VoiceRequest(SoundCue.HandWeaponShot, 1.0, 1.0f, Priority: 70, PerceivedGain: 0.8f, MinRetriggerSeconds: 0f));
        var second = pool.TryAcquire(new VoiceRequest(SoundCue.HandWeaponShot, 1.2, 1.0f, Priority: 70, PerceivedGain: 0.8f, MinRetriggerSeconds: 0f));

        var third = pool.TryAcquire(new VoiceRequest(SoundCue.HandWeaponShot, 1.4, 1.0f, Priority: 70, PerceivedGain: 0.8f, MinRetriggerSeconds: 0f));
        Assert.Equal(VoiceAcquireStatus.Stolen, third.Status);
        Assert.Equal(first.SlotIndex, third.SlotIndex);
        Assert.True(pool.IsActive(second.SlotIndex, second.Generation));
    }

    [Fact]
    public void VoicePool_EnforcesMinRetriggerSpacingPerCue()
    {
        var pool = new VoicePoolPolicy(maxVoices: 8);

        var hit1 = pool.TryAcquire(VoiceRequest.FromCue(SoundCue.ProjectileImpact, nowSeconds: 5.000, durationSeconds: 0.12f));
        var hit2 = pool.TryAcquire(VoiceRequest.FromCue(SoundCue.ProjectileImpact, nowSeconds: 5.010, durationSeconds: 0.12f));
        var other = pool.TryAcquire(VoiceRequest.FromCue(SoundCue.BlockPlace, nowSeconds: 5.010, durationSeconds: 0.13f));
        var hit3 = pool.TryAcquire(VoiceRequest.FromCue(SoundCue.ProjectileImpact, nowSeconds: 5.050, durationSeconds: 0.12f));

        Assert.Equal(VoiceAcquireStatus.Allocated, hit1.Status);
        Assert.Equal(VoiceAcquireStatus.Throttled, hit2.Status);
        Assert.Equal(VoiceAcquireStatus.Allocated, other.Status);
        Assert.Equal(VoiceAcquireStatus.Allocated, hit3.Status);
    }

    [Fact]
    public void VoicePool_LoopingVoicePersistsAcrossAdvanceUntilReleasedAndSupportsGainUpdates()
    {
        var pool = new VoicePoolPolicy(maxVoices: 4);
        var loop = pool.TryAcquire(VoiceRequest.FromCue(SoundCue.ThrusterLoop, nowSeconds: 1.0, durationSeconds: 1.0f, perceivedGain: 0.5f));
        var oneShot = pool.TryAcquire(VoiceRequest.FromCue(SoundCue.UiClick, nowSeconds: 1.0, durationSeconds: 0.05f, perceivedGain: 0.6f));

        Assert.True(loop.Acquired && oneShot.Acquired);
        Assert.True(pool.UpdateSlot(loop.SlotIndex, loop.Generation, 0.9f));
        Assert.Equal(0.9f, pool.GetSlot(loop.SlotIndex).PerceivedGain, 4);

        pool.Advance(100.0);
        Assert.True(pool.IsActive(loop.SlotIndex, loop.Generation));
        Assert.False(pool.IsActive(oneShot.SlotIndex, oneShot.Generation));
        Assert.Equal(1, pool.ActiveCount);

        Assert.True(pool.Release(loop.SlotIndex, loop.Generation));
        Assert.Equal(0, pool.ActiveCount);
    }

    [Fact]
    public void VoicePool_SetMaxVoicesShrinkDeactivatesExcessSlots()
    {
        var pool = new VoicePoolPolicy(maxVoices: 4);
        var handles = new VoiceAllocation[4];
        for (int i = 0; i < 4; i++)
            handles[i] = pool.TryAcquire(new VoiceRequest(SoundCue.BlockBreak, 1.0 + i * 0.1, 2.0f, 60, 0.8f, MinRetriggerSeconds: 0f));

        Assert.Equal(4, pool.ActiveCount);
        pool.SetMaxVoices(2);
        Assert.Equal(2, pool.MaxVoices);
        Assert.Equal(2, pool.ActiveCount);
        Assert.True(pool.IsActive(handles[0].SlotIndex, handles[0].Generation));
        Assert.True(pool.IsActive(handles[1].SlotIndex, handles[1].Generation));
        Assert.False(pool.IsActive(handles[2].SlotIndex, handles[2].Generation));
        Assert.False(pool.IsActive(handles[3].SlotIndex, handles[3].Generation));
    }

    [Fact]
    public void VoicePool_ThousandRapidMinigunShots_ReusesSlotsWithZeroHeapAllocations()
    {
        var pool = new VoicePoolPolicy(maxVoices: 4);

        // Warm up JIT before measuring heap allocations.
        var warmupReq = new VoiceRequest(SoundCue.HandWeaponShot, 0.0, 0.80f, Priority: 70, PerceivedGain: 0.8f);
        _ = pool.TryAcquire(in warmupReq);
        pool.Reset();

        long before = GC.GetAllocatedBytesForCurrentThread();

        int acquiredCount = 0;
        int stolenCount = 0;
        int maxActiveObserved = 0;
        bool slotIndexValid = true;
        double t = 0.0;
        for (int i = 0; i < 1000; i++)
        {
            // 100 ms minigun cadence (as in the original), overlapping duration forces steady slot reuse and stealing.
            t += 0.100;
            var req = new VoiceRequest(SoundCue.HandWeaponShot, t, DurationSeconds: 0.80f, Priority: 70, PerceivedGain: 0.8f);
            var alloc = pool.TryAcquire(in req);
            if (alloc.Acquired)
                acquiredCount++;
            if (alloc.Status == VoiceAcquireStatus.Stolen)
                stolenCount++;
            if (alloc.SlotIndex < 0 || alloc.SlotIndex >= pool.MaxVoices)
                slotIndexValid = false;
            int active = pool.ActiveCount;
            if (active > maxActiveObserved)
                maxActiveObserved = active;
        }

        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(1000, acquiredCount);
        Assert.True(stolenCount > 900);
        Assert.True(slotIndexValid);
        Assert.Equal(pool.MaxVoices, maxActiveObserved);
        Assert.Equal(0L, after - before);
    }
}
