// Ours: pure, zero-allocation voice pool allocation, stealing, and retrigger-spacing policy (Godot-free).

namespace OpenCorneroids.Simulation.Audio;

/// <summary>Outcome of attempting to acquire a voice slot from <see cref="VoicePoolPolicy"/>.</summary>
public enum VoiceAcquireStatus
{
    /// <summary>An idle slot was assigned.</summary>
    Allocated = 0,
    /// <summary>All slots were busy; a lower-priority or quieter/older slot was stolen.</summary>
    Stolen = 1,
    /// <summary>Skipped because the same cue triggered within its minimum retrigger spacing.</summary>
    Throttled = 2,
    /// <summary>Skipped because the request was silent/invalid or all active slots had higher priority.</summary>
    Rejected = 3,
}

/// <summary>Value-type request passed to <see cref="VoicePoolPolicy.TryAcquire"/> (zero allocation).</summary>
public readonly record struct VoiceRequest(
    SoundCue Cue,
    double NowSeconds,
    float DurationSeconds,
    int Priority,
    float PerceivedGain,
    bool IsLooping = false,
    float? MinRetriggerSeconds = null)
{
    /// <summary>Creates a request using catalog defaults for priority, looping, and retrigger spacing.</summary>
    public static VoiceRequest FromCue(
        SoundCue cue,
        double nowSeconds,
        float durationSeconds,
        float perceivedGain = 1.0f,
        int? priorityOverride = null,
        float? minRetriggerOverride = null)
    {
        var meta = SoundCueCatalog.Get(cue);
        return new VoiceRequest(
            cue,
            nowSeconds,
            durationSeconds,
            priorityOverride ?? meta.Priority,
            perceivedGain,
            meta.IsLooping,
            minRetriggerOverride);
    }
}

/// <summary>Result of <see cref="VoicePoolPolicy.TryAcquire"/>.</summary>
public readonly record struct VoiceAllocation(
    VoiceAcquireStatus Status,
    int SlotIndex,
    int Generation,
    SoundCue? EvictedCue)
{
    /// <summary>True when a slot was granted (either idle or stolen).</summary>
    public bool Acquired => Status is VoiceAcquireStatus.Allocated or VoiceAcquireStatus.Stolen;
}

/// <summary>Read-only snapshot of a single voice slot's state.</summary>
public readonly record struct VoiceSlotInfo(
    int SlotIndex,
    bool Active,
    SoundCue Cue,
    int Priority,
    float PerceivedGain,
    double StartTimeSeconds,
    double EndTimeSeconds,
    bool IsLooping,
    int Generation);

/// <summary>
/// Pure, Godot-free voice pool controller enforcing a configurable maximum simultaneous voice count,
/// priority/loudness/age stealing, and per-cue minimum retrigger spacing with zero per-shot heap allocations.
/// </summary>
public sealed class VoicePoolPolicy
{
    /// <summary>Default maximum concurrent voices (matches <c>cl_sound_voices</c> default).</summary>
    public const int DefaultMaxVoices = 32;

    /// <summary>Minimum allowed voice limit.</summary>
    public const int MinVoices = 1;

    /// <summary>Maximum allowed voice limit.</summary>
    public const int MaxSupportedVoices = 128;

    const float MinNonLoopDurationSeconds = 0.01f;

    struct SlotState
    {
        public bool Active;
        public SoundCue Cue;
        public int Priority;
        public float PerceivedGain;
        public double StartTimeSeconds;
        public double EndTimeSeconds;
        public bool IsLooping;
        public int Generation;
    }

    SlotState[] slots;
    readonly double[] lastTriggerTime;
    int maxVoices;

    public VoicePoolPolicy(int maxVoices = DefaultMaxVoices)
    {
        this.maxVoices = Math.Clamp(maxVoices, MinVoices, MaxSupportedVoices);
        slots = new SlotState[Math.Max(this.maxVoices, DefaultMaxVoices)];
        lastTriggerTime = new double[SoundCueCatalog.Count];
        ResetRetriggerHistory();
    }

    /// <summary>Current active voice limit.</summary>
    public int MaxVoices => maxVoices;

    /// <summary>Number of currently occupied slots within [0, <see cref="MaxVoices"/>).</summary>
    public int ActiveCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < maxVoices; i++)
            {
                if (slots[i].Active)
                    count++;
            }
            return count;
        }
    }

    /// <summary>
    /// Updates the active voice limit. Shrinking deactivates any slots at indices &gt;= the new limit.
    /// Growing beyond the current backing array allocates only during resize, never during playback.
    /// </summary>
    public void SetMaxVoices(int newMaxVoices)
    {
        int clamped = Math.Clamp(newMaxVoices, MinVoices, MaxSupportedVoices);
        if (clamped > slots.Length)
            Array.Resize(ref slots, clamped);

        if (clamped < maxVoices)
        {
            for (int i = clamped; i < maxVoices; i++)
            {
                if (slots[i].Active)
                {
                    slots[i].Active = false;
                    slots[i].Generation = NextGeneration(slots[i].Generation);
                }
            }
        }
        maxVoices = clamped;
    }

    /// <summary>Expires any non-looping voices whose playback window has finished by <paramref name="nowSeconds"/>.</summary>
    public void Advance(double nowSeconds)
    {
        if (!double.IsFinite(nowSeconds))
            return;

        for (int i = 0; i < maxVoices; i++)
        {
            ref var slot = ref slots[i];
            if (slot.Active && !slot.IsLooping && nowSeconds >= slot.EndTimeSeconds)
                slot.Active = false;
        }
    }

    /// <summary>
    /// Attempts to allocate or steal a voice slot for <paramref name="request"/> without heap allocations.
    /// </summary>
    public VoiceAllocation TryAcquire(in VoiceRequest request)
    {
        int cueIndex = (int)request.Cue;
        if ((uint)cueIndex >= (uint)lastTriggerTime.Length)
            return new VoiceAllocation(VoiceAcquireStatus.Rejected, -1, 0, null);
        if (!double.IsFinite(request.NowSeconds))
            return new VoiceAllocation(VoiceAcquireStatus.Rejected, -1, 0, null);
        if (!float.IsFinite(request.PerceivedGain) || request.PerceivedGain <= 0f)
            return new VoiceAllocation(VoiceAcquireStatus.Rejected, -1, 0, null);

        Advance(request.NowSeconds);

        float minSpacing = request.MinRetriggerSeconds ?? SoundCueCatalog.Get(request.Cue).MinRetriggerSeconds;
        if (float.IsFinite(minSpacing) && minSpacing > 0f)
        {
            double prev = lastTriggerTime[cueIndex];
            if (double.IsFinite(prev))
            {
                double dt = request.NowSeconds - prev;
                if (dt >= 0.0 && dt < minSpacing)
                    return new VoiceAllocation(VoiceAcquireStatus.Throttled, -1, 0, null);
            }
        }

        // First pass: find an idle slot.
        int freeIndex = -1;
        for (int i = 0; i < maxVoices; i++)
        {
            if (!slots[i].Active)
            {
                freeIndex = i;
                break;
            }
        }

        if (freeIndex >= 0)
        {
            int gen = AssignSlot(freeIndex, in request);
            lastTriggerTime[cueIndex] = request.NowSeconds;
            return new VoiceAllocation(VoiceAcquireStatus.Allocated, freeIndex, gen, null);
        }

        // Second pass: steal the lowest-priority, then quietest, then oldest eligible slot.
        int victimIndex = -1;
        for (int i = 0; i < maxVoices; i++)
        {
            ref readonly var candidate = ref slots[i];
            if (candidate.Priority > request.Priority)
                continue;

            if (victimIndex < 0 || IsBetterVictim(in candidate, in slots[victimIndex]))
                victimIndex = i;
        }

        if (victimIndex < 0)
            return new VoiceAllocation(VoiceAcquireStatus.Rejected, -1, 0, null);

        SoundCue evicted = slots[victimIndex].Cue;
        int stolenGen = AssignSlot(victimIndex, in request);
        lastTriggerTime[cueIndex] = request.NowSeconds;
        return new VoiceAllocation(VoiceAcquireStatus.Stolen, victimIndex, stolenGen, evicted);
    }

    /// <summary>Updates perceived loudness of an active voice (e.g. moving looping thruster or drill).</summary>
    public bool UpdateSlot(int slotIndex, int generation, float perceivedGain)
    {
        if ((uint)slotIndex >= (uint)maxVoices)
            return false;
        ref var slot = ref slots[slotIndex];
        if (!slot.Active || slot.Generation != generation)
            return false;
        slot.PerceivedGain = float.IsFinite(perceivedGain) ? MathF.Max(0f, perceivedGain) : 0f;
        return true;
    }

    /// <summary>Releases a voice slot if it still matches <paramref name="generation"/>.</summary>
    public bool Release(int slotIndex, int generation)
    {
        if ((uint)slotIndex >= (uint)maxVoices)
            return false;
        ref var slot = ref slots[slotIndex];
        if (!slot.Active || slot.Generation != generation)
            return false;
        slot.Active = false;
        slot.Generation = NextGeneration(slot.Generation);
        return true;
    }

    /// <summary>Returns true when <paramref name="slotIndex"/> is active and still owned by <paramref name="generation"/>.</summary>
    public bool IsActive(int slotIndex, int generation)
    {
        if ((uint)slotIndex >= (uint)maxVoices)
            return false;
        ref readonly var slot = ref slots[slotIndex];
        return slot.Active && slot.Generation == generation;
    }

    /// <summary>Returns a snapshot of slot <paramref name="slotIndex"/>.</summary>
    public VoiceSlotInfo GetSlot(int slotIndex)
    {
        if ((uint)slotIndex >= (uint)maxVoices)
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, $"Slot index must be in [0, {maxVoices}).");
        ref readonly var slot = ref slots[slotIndex];
        return new VoiceSlotInfo(
            slotIndex,
            slot.Active,
            slot.Cue,
            slot.Priority,
            slot.PerceivedGain,
            slot.StartTimeSeconds,
            slot.EndTimeSeconds,
            slot.IsLooping,
            slot.Generation);
    }

    /// <summary>Clears all active voices and retrigger timestamps (e.g. on world unload or scene reset).</summary>
    public void Reset()
    {
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].Active)
            {
                slots[i].Active = false;
                slots[i].Generation = NextGeneration(slots[i].Generation);
            }
        }
        ResetRetriggerHistory();
    }

    int AssignSlot(int index, in VoiceRequest request)
    {
        ref var slot = ref slots[index];
        int gen = NextGeneration(slot.Generation);
        float safeDur = float.IsFinite(request.DurationSeconds) && request.DurationSeconds > MinNonLoopDurationSeconds
            ? request.DurationSeconds
            : MinNonLoopDurationSeconds;

        slot.Active = true;
        slot.Cue = request.Cue;
        slot.Priority = request.Priority;
        slot.PerceivedGain = request.PerceivedGain;
        slot.StartTimeSeconds = request.NowSeconds;
        slot.EndTimeSeconds = request.IsLooping ? double.PositiveInfinity : request.NowSeconds + safeDur;
        slot.IsLooping = request.IsLooping;
        slot.Generation = gen;
        return gen;
    }

    static bool IsBetterVictim(in SlotState candidate, in SlotState currentBest)
    {
        if (candidate.Priority != currentBest.Priority)
            return candidate.Priority < currentBest.Priority;
        if (candidate.PerceivedGain != currentBest.PerceivedGain)
            return candidate.PerceivedGain < currentBest.PerceivedGain;
        return candidate.StartTimeSeconds < currentBest.StartTimeSeconds;
    }

    static int NextGeneration(int current) => current == int.MaxValue ? 1 : current + 1;

    void ResetRetriggerHistory()
    {
        for (int i = 0; i < lastTriggerTime.Length; i++)
            lastTriggerTime[i] = double.NegativeInfinity;
    }
}
