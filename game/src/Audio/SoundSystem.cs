// Ours: the original game has no audio; this node owns pre-synthesised procedural AudioStreamWav caches and
// pre-allocated 3D/2D voice pools driven by OpenCorneroids.Simulation.Audio.

using Godot;
using OpenCorneroids.Game.Settings;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.Audio;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Game.Audio;

/// <summary>
/// Procedural sound playback system using pre-allocated <see cref="AudioStreamPlayer3D"/> (world) and
/// <see cref="AudioStreamPlayer"/> (UI/local) pools backed by <see cref="VoicePoolPolicy"/> and
/// <see cref="SoundBankSynth"/>. Keeps all Godot <see cref="AudioStreamWav"/> resources as instance fields cleared on
/// <see cref="_ExitTree"/> so nothing leaks past engine shutdown.
/// </summary>
public partial class SoundSystem : Node3D
{
    const int WorldPoolCapacity = 64;
    const int LocalPoolCapacity = 8;
    const float WorldUnitSize = 6.0f;
    const float WorldReferenceDistance = 4.0f;
    const float WorldMaxDistance = 90.0f;

    readonly record struct CachedStream(AudioStreamWav Stream, float DurationSeconds);

    struct SlotMixState
    {
        public SoundCategory Category;
        public float BaseGain;
    }

    struct ThrusterSlotState
    {
        public WorldObject? Owner;
        public int Generation;
        public ulong LastSeenFrame;
        public float PitchDetune;
    }

    static SoundSystem? _active;

    /// <summary>The active in-tree sound system, or null outside the scene tree.</summary>
    public static SoundSystem? Current =>
        _active is { } s && IsInstanceValid(s) && s.IsInsideTree() ? s : null;

    /// <summary>Safe static entry point for classic UI widgets (no closure capture of any Godot object).</summary>
    public static void PlayUiClick() => Current?.PlayUi(SoundCue.UiClick);

    readonly TreeSubscriptionGate _cvarSubscription = new();
    readonly VoicePoolPolicy _worldPool = new(VoicePoolPolicy.DefaultMaxVoices);
    readonly VoicePoolPolicy _localPool = new(LocalPoolCapacity);

    readonly AudioStreamPlayer3D[] _worldPlayers = new AudioStreamPlayer3D[WorldPoolCapacity];
    readonly AudioStreamPlayer[] _localPlayers = new AudioStreamPlayer[LocalPoolCapacity];
    readonly SlotMixState[] _worldMix = new SlotMixState[WorldPoolCapacity];
    readonly SlotMixState[] _localMix = new SlotMixState[LocalPoolCapacity];

    readonly Dictionary<SoundCue, CachedStream> _defaultStreams = new(SoundCueCatalog.Count);
    readonly Dictionary<int, CachedStream> _weaponStreams = new();
    readonly Dictionary<int, CachedStream> _thrusterStreams = new();

    readonly Dictionary<WorldObject, int> _thrusterByObject = new();
    readonly ThrusterSlotState[] _thrusterSlots = new ThrusterSlotState[WorldPoolCapacity];
    ulong _thrusterFrame;

    int _drillSlot = -1;
    int _drillGen;
    double _lastAudioActivitySeconds = double.NegativeInfinity;

    bool _playersBuilt;
    bool _enabled = true;
    float _masterVolume = 0.8f;
    float _effectsVolume = 1.0f;
    float _uiVolume = 1.0f;
    int _maxVoices = VoicePoolPolicy.DefaultMaxVoices;

    static CvarStore Cvars => GameSettings.Cvars;
    static double NowSeconds => Time.GetTicksUsec() * 1e-6;

    public override void _EnterTree()
    {
        base._EnterTree();
        EnsurePlayersBuilt();
        EnsureDefaultBank();
        RefreshSettings();
        _cvarSubscription.OnEnterTree(() => Cvars.Changed += OnCvarChanged);
        _active = this;
    }

    public override void _ExitTree()
    {
        if (ReferenceEquals(_active, this))
            _active = null;
        _cvarSubscription.OnExitTree(() => Cvars.Changed -= OnCvarChanged);

        // Stop every voice and drop every AudioStreamWav reference before Godot runs its ObjectDB/RID leak checks.
        bool hadRecentAudio = StopAllVoices(clearStreams: true)
            || (NowSeconds - _lastAudioActivitySeconds) < 0.25;
        _defaultStreams.Clear();
        _weaponStreams.Clear();
        _thrusterStreams.Clear();
        if (hadRecentAudio)
            WaitForAudioMixDrain();
        base._ExitTree();
    }

    /// <summary>Plays a 2D UI sound cue (respecting <c>cl_sound</c>, <c>cl_volume</c>, and <c>cl_volume_ui</c>).</summary>
    public void PlayUi(SoundCue cue, float gainScale = 1f, float pitchScale = 1f) =>
        PlayLocal(cue, gainScale, pitchScale);

    /// <summary>Plays a non-positional 2D cue (UI clicks, pickups, crafting, suit alerts, heartbeat, death).</summary>
    public void PlayLocal(SoundCue cue, float gainScale = 1f, float pitchScale = 1f)
    {
        if (!_enabled || !IsInsideTree())
            return;
        if (!_defaultStreams.TryGetValue(cue, out var cached))
            return;

        var meta = SoundCueCatalog.Get(cue);
        float cueGain = meta.DefaultGain * Math.Clamp(float.IsFinite(gainScale) ? gainScale : 1f, 0f, 2f);
        float categoryVolume = CategoryVolume(meta.Category);
        float effectiveGain = AudioMixMath.EffectiveGain(_enabled, _masterVolume, categoryVolume, cueGain);
        if (effectiveGain <= 0f)
            return;

        var req = VoiceRequest.FromCue(cue, NowSeconds, cached.DurationSeconds, perceivedGain: effectiveGain);
        var alloc = _localPool.TryAcquire(in req);
        if (!alloc.Acquired)
            return;

        var player = _localPlayers[alloc.SlotIndex];
        _localMix[alloc.SlotIndex] = new SlotMixState { Category = meta.Category, BaseGain = cueGain };
        if (!ReferenceEquals(player.Stream, cached.Stream))
            player.Stream = cached.Stream;
        player.VolumeDb = AudioMixMath.GainToDb(effectiveGain);
        player.PitchScale = ClampPitch(pitchScale);
        player.Play();
        _lastAudioActivitySeconds = NowSeconds;
    }

    /// <summary>Plays a 3D positional world cue at <paramref name="worldPos"/> using the pooled 3D voice table.</summary>
    public void PlayWorld(SoundCue cue, Vector3 worldPos, float gainScale = 1f, float pitchScale = 1f)
    {
        if (!_enabled || !IsInsideTree())
            return;
        if (!_defaultStreams.TryGetValue(cue, out var cached))
            return;

        var meta = SoundCueCatalog.Get(cue);
        float cueGain = meta.DefaultGain * Math.Clamp(float.IsFinite(gainScale) ? gainScale : 1f, 0f, 2f);
        PlayWorldClip(cue, meta.Category, cached, worldPos, cueGain, meta.Priority, pitchScale);
    }

    /// <summary>
    /// Plays a hand weapon or ship cannon shot tailored to <paramref name="profile"/> at <paramref name="worldPos"/>.
    /// Streams are cached per <see cref="WeaponSoundProfile.VariantKey"/> so repeated shots allocate nothing.
    /// </summary>
    public void PlayWeaponShot(WeaponSoundProfile profile, Vector3 worldPos, float pitchScale = 1f)
    {
        if (!_enabled || !IsInsideTree())
            return;

        var cue = profile.IsShipGun ? SoundCue.ShipGunShot : SoundCue.HandWeaponShot;
        var meta = SoundCueCatalog.Get(cue);
        var cached = GetOrCreateWeaponStream(profile);
        float cueGain = meta.DefaultGain * Math.Clamp(profile.Gain, 0.2f, 1.2f);
        PlayWorldClip(cue, meta.Category, cached, worldPos, cueGain, meta.Priority, pitchScale);
    }

    /// <summary>
    /// Maintains the continuous 3D looping mining drill sound while <paramref name="active"/> is true, stopping and
    /// releasing its voice slot cleanly the moment drilling ends.
    /// </summary>
    public void UpdateDrillLoop(bool active, Vector3 worldPos)
    {
        if (!active || !_enabled || !IsInsideTree())
        {
            StopDrillLoop();
            return;
        }

        if (!_defaultStreams.TryGetValue(SoundCue.DrillLoop, out var cached))
            return;

        var meta = SoundCueCatalog.Get(SoundCue.DrillLoop);
        float effectiveGain = AudioMixMath.EffectiveGain(_enabled, _masterVolume, _effectsVolume, meta.DefaultGain);
        if (effectiveGain <= 0f)
        {
            StopDrillLoop();
            return;
        }

        float dist = worldPos.DistanceTo(ListenerPosition());
        float perceived = effectiveGain * AudioMixMath.DistanceAttenuation(dist, WorldReferenceDistance, WorldMaxDistance);
        if (perceived <= 0f)
        {
            StopDrillLoop();
            return;
        }

        if (_drillSlot >= 0 && _worldPool.IsActive(_drillSlot, _drillGen))
        {
            var existing = _worldPlayers[_drillSlot];
            existing.GlobalPosition = worldPos;
            existing.VolumeDb = AudioMixMath.GainToDb(effectiveGain);
            _worldMix[_drillSlot] = new SlotMixState { Category = SoundCategory.Effects, BaseGain = meta.DefaultGain };
            _worldPool.UpdateSlot(_drillSlot, _drillGen, perceived);
            if (!existing.Playing)
                existing.Play();
            return;
        }

        var req = VoiceRequest.FromCue(SoundCue.DrillLoop, NowSeconds, cached.DurationSeconds, perceivedGain: perceived);
        var alloc = _worldPool.TryAcquire(in req);
        if (!alloc.Acquired)
            return;

        ClearEvictedOwnership(alloc.SlotIndex);
        _drillSlot = alloc.SlotIndex;
        _drillGen = alloc.Generation;

        var player = _worldPlayers[alloc.SlotIndex];
        _worldMix[alloc.SlotIndex] = new SlotMixState { Category = SoundCategory.Effects, BaseGain = meta.DefaultGain };
        player.GlobalPosition = worldPos;
        if (!ReferenceEquals(player.Stream, cached.Stream))
            player.Stream = cached.Stream;
        player.VolumeDb = AudioMixMath.GainToDb(effectiveGain);
        player.PitchScale = 1.0f;
        player.Play();
        _lastAudioActivitySeconds = NowSeconds;
    }

    /// <summary>Stops the active looping drill voice if running.</summary>
    public void StopDrillLoop()
    {
        if (_drillSlot < 0)
            return;
        int slot = _drillSlot;
        int gen = _drillGen;
        _drillSlot = -1;
        _drillGen = 0;
        if (_worldPool.Release(slot, gen))
        {
            _worldPlayers[slot].Stop();
            _lastAudioActivitySeconds = NowSeconds;
        }
    }

    /// <summary>
    /// Synchronizes pooled 3D looping <see cref="SoundCue.ThrusterLoop"/> voices with all currently active ship
    /// thrusters (scaled by <see cref="ThrusterSoundProfile"/> force and throttle), releasing idle, unpowered, or
    /// destroyed thrusters cleanly with zero per-frame heap allocations in steady state.
    /// </summary>
    public void SyncThrusters(IReadOnlyList<ShipGrid> ships, Vector3 listenerPos)
    {
        if (!_enabled || !IsInsideTree())
        {
            StopAllThrusters();
            return;
        }

        ulong frame = ++_thrusterFrame;
        double now = NowSeconds;
        var meta = SoundCueCatalog.Get(SoundCue.ThrusterLoop);
        float busGain = AudioMixMath.EffectiveGain(_enabled, _masterVolume, _effectsVolume, meta.DefaultGain);
        if (busGain <= 0f)
        {
            StopAllThrusters();
            return;
        }

        for (int s = 0; s < ships.Count; s++)
        {
            var ship = ships[s];
            if (!IsInstanceValid(ship) || ship.IsAsteroid)
                continue;

            var thrusters = ship.Systems.Thrusters;
            for (int t = 0; t < thrusters.Count; t++)
            {
                var thruster = thrusters[t];
                float throttle = AudioCueRules.EffectiveThrusterThrottle(thruster.Throttle, thruster.Lit, thruster.Availability);
                if (throttle <= 0f)
                    continue;

                var profile = ThrusterSoundProfile.FromComponent(thruster.Component);
                float thrusterGain = profile.EffectiveGain(throttle);
                if (thrusterGain <= 0f)
                    continue;

                var worldPos = ship.ToGlobal(thruster.Mount.LocalPosition.ToGodot());
                float dist = worldPos.DistanceTo(listenerPos);
                float atten = AudioMixMath.DistanceAttenuation(dist, WorldReferenceDistance, WorldMaxDistance);
                float baseCueGain = meta.DefaultGain * thrusterGain;
                float effectiveGain = AudioMixMath.EffectiveGain(_enabled, _masterVolume, _effectsVolume, baseCueGain);
                float perceived = effectiveGain * atten;
                if (perceived <= 0f)
                    continue;

                var obj = thruster.Object;
                // Modulate playback pitch smoothly with throttle spool-up + subtle deterministic detune per thruster.
                float throttlePitchFactor = profile.PitchScale > 0f ? profile.EffectivePitch(throttle) / profile.PitchScale : 1f;

                if (_thrusterByObject.TryGetValue(obj, out int slotIndex)
                    && _thrusterSlots[slotIndex].Owner == obj
                    && _worldPool.IsActive(slotIndex, _thrusterSlots[slotIndex].Generation))
                {
                    ref var activeSlot = ref _thrusterSlots[slotIndex];
                    activeSlot.LastSeenFrame = frame;
                    var existing = _worldPlayers[slotIndex];
                    existing.GlobalPosition = worldPos;
                    existing.VolumeDb = AudioMixMath.GainToDb(effectiveGain);
                    existing.PitchScale = ClampPitch(throttlePitchFactor * activeSlot.PitchDetune);
                    _worldMix[slotIndex] = new SlotMixState { Category = SoundCategory.Effects, BaseGain = baseCueGain };
                    _worldPool.UpdateSlot(slotIndex, activeSlot.Generation, perceived);
                    if (!existing.Playing)
                        existing.Play();
                    continue;
                }

                // Remove stale map entry if the previous slot was stolen by a higher-priority sound.
                _thrusterByObject.Remove(obj);

                var cached = GetOrCreateThrusterStream(profile);
                var req = VoiceRequest.FromCue(SoundCue.ThrusterLoop, now, cached.DurationSeconds, perceivedGain: perceived);
                var alloc = _worldPool.TryAcquire(in req);
                if (!alloc.Acquired)
                    continue;

                ClearEvictedOwnership(alloc.SlotIndex);
                float detune = AudioCueRules.ThrusterPitchDetune(obj.Id);
                _thrusterSlots[alloc.SlotIndex] = new ThrusterSlotState
                {
                    Owner = obj,
                    Generation = alloc.Generation,
                    LastSeenFrame = frame,
                    PitchDetune = detune,
                };
                _thrusterByObject[obj] = alloc.SlotIndex;

                var player = _worldPlayers[alloc.SlotIndex];
                _worldMix[alloc.SlotIndex] = new SlotMixState { Category = SoundCategory.Effects, BaseGain = baseCueGain };
                player.GlobalPosition = worldPos;
                if (!ReferenceEquals(player.Stream, cached.Stream))
                    player.Stream = cached.Stream;
                player.VolumeDb = AudioMixMath.GainToDb(effectiveGain);
                player.PitchScale = ClampPitch(throttlePitchFactor * detune);
                player.Play(AudioCueRules.ThrusterLoopPhaseOffset(obj.Id, cached.DurationSeconds));
                _lastAudioActivitySeconds = now;
            }
        }

        // Release any thruster voice whose thruster became idle, lost power, or belonged to a removed ship.
        for (int i = 0; i < WorldPoolCapacity; i++)
        {
            ref var slot = ref _thrusterSlots[i];
            if (slot.Owner is null || slot.LastSeenFrame == frame)
                continue;
            _thrusterByObject.Remove(slot.Owner);
            if (_worldPool.Release(i, slot.Generation))
                _worldPlayers[i].Stop();
            slot = default;
        }
    }

    /// <summary>
    /// Stops all 3D world voices (drills, thrusters, shots, impacts, doors) and drops world object references when
    /// leaving a world to the menu or loading another world, while keeping UI sounds intact.
    /// </summary>
    public void StopWorldSounds()
    {
        StopDrillLoop();
        StopAllThrusters();
        if (_playersBuilt)
        {
            for (int i = 0; i < WorldPoolCapacity; i++)
            {
                if (_worldPlayers[i].Playing)
                    _lastAudioActivitySeconds = NowSeconds;
                _worldPlayers[i].Stop();
            }
            for (int i = 0; i < LocalPoolCapacity; i++)
            {
                if (_localMix[i].Category != SoundCategory.Ui && IsInstanceValid(_localPlayers[i]))
                {
                    if (_localPlayers[i].Playing)
                        _lastAudioActivitySeconds = NowSeconds;
                    _localPlayers[i].Stop();
                }
            }
        }
        _worldPool.Reset();
    }

    void PlayWorldClip(
        SoundCue cue,
        SoundCategory category,
        CachedStream cached,
        Vector3 worldPos,
        float cueGain,
        int priority,
        float pitchScale)
    {
        float categoryVolume = CategoryVolume(category);
        float effectiveGain = AudioMixMath.EffectiveGain(_enabled, _masterVolume, categoryVolume, cueGain);
        if (effectiveGain <= 0f)
            return;

        float dist = worldPos.DistanceTo(ListenerPosition());
        float perceived = effectiveGain * AudioMixMath.DistanceAttenuation(dist, WorldReferenceDistance, WorldMaxDistance);
        if (perceived <= 0f)
            return;

        var req = new VoiceRequest(cue, NowSeconds, cached.DurationSeconds, priority, PerceivedGain: perceived, IsLooping: false);
        var alloc = _worldPool.TryAcquire(in req);
        if (!alloc.Acquired)
            return;

        ClearEvictedOwnership(alloc.SlotIndex);

        var player = _worldPlayers[alloc.SlotIndex];
        _worldMix[alloc.SlotIndex] = new SlotMixState { Category = category, BaseGain = cueGain };
        player.GlobalPosition = worldPos;
        if (!ReferenceEquals(player.Stream, cached.Stream))
            player.Stream = cached.Stream;
        player.VolumeDb = AudioMixMath.GainToDb(effectiveGain);
        player.PitchScale = ClampPitch(pitchScale);
        player.Play();
        _lastAudioActivitySeconds = NowSeconds;
    }

    void EnsurePlayersBuilt()
    {
        if (_playersBuilt)
            return;
        _playersBuilt = true;

        for (int i = 0; i < WorldPoolCapacity; i++)
        {
            var player = new AudioStreamPlayer3D
            {
                Name = $"Voice3D_{i}",
                AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
                UnitSize = WorldUnitSize,
                MaxDistance = WorldMaxDistance,
            };
            AddChild(player);
            _worldPlayers[i] = player;
        }

        for (int i = 0; i < LocalPoolCapacity; i++)
        {
            var player = new AudioStreamPlayer { Name = $"Voice2D_{i}" };
            AddChild(player);
            _localPlayers[i] = player;
        }
    }

    void EnsureDefaultBank()
    {
        if (_defaultStreams.Count == SoundCueCatalog.Count)
            return;
        _defaultStreams.Clear();
        var bank = SoundBankSynth.SynthesizeDefaultBank();
        foreach (var (cue, clip) in bank)
            _defaultStreams[cue] = new CachedStream(CreateWavStream(clip), clip.DurationSeconds);
    }

    CachedStream GetOrCreateWeaponStream(WeaponSoundProfile profile)
    {
        if (_weaponStreams.TryGetValue(profile.VariantKey, out var cached))
            return cached;
        uint seed = SoundBankSynth.DeriveCueSeed(SoundBankSynth.DefaultSeed,
            profile.IsShipGun ? SoundCue.ShipGunShot : SoundCue.HandWeaponShot, profile.VariantKey);
        var clip = SoundBankSynth.SynthesizeWeaponShot(profile, seed);
        cached = new CachedStream(CreateWavStream(clip), clip.DurationSeconds);
        _weaponStreams[profile.VariantKey] = cached;
        return cached;
    }

    CachedStream GetOrCreateThrusterStream(ThrusterSoundProfile profile)
    {
        // Bucket by rounded pitch scale (2% resolution) so all thrusters of the same tier share one AudioStreamWav.
        int key = (int)MathF.Round(profile.PitchScale * 50f);
        if (_thrusterStreams.TryGetValue(key, out var cached))
            return cached;
        uint seed = SoundBankSynth.DeriveCueSeed(SoundBankSynth.DefaultSeed, SoundCue.ThrusterLoop, key);
        var clip = SoundBankSynth.SynthesizeThrusterLoop(profile, seed);
        cached = new CachedStream(CreateWavStream(clip), clip.DurationSeconds);
        _thrusterStreams[key] = cached;
        return cached;
    }

    static AudioStreamWav CreateWavStream(PcmClip clip)
    {
        var wav = new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = clip.SampleRate,
            Stereo = false,
            Data = clip.ToPcm16Bytes(),
        };
        if (clip.IsLooping)
        {
            wav.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
            wav.LoopBegin = 0;
            wav.LoopEnd = clip.Samples.Length;
        }
        return wav;
    }

    void OnCvarChanged(Cvar cvar, double _)
    {
        if (cvar != Simulation.Settings.Cvars.Sound
            && cvar != Simulation.Settings.Cvars.Volume
            && cvar != Simulation.Settings.Cvars.VolumeEffects
            && cvar != Simulation.Settings.Cvars.VolumeUi
            && cvar != Simulation.Settings.Cvars.SoundVoices)
            return;

        RefreshSettings();
    }

    void RefreshSettings()
    {
        _enabled = Cvars.Bool(Simulation.Settings.Cvars.Sound);
        _masterVolume = Cvars.Float(Simulation.Settings.Cvars.Volume);
        _effectsVolume = Cvars.Float(Simulation.Settings.Cvars.VolumeEffects);
        _uiVolume = Cvars.Float(Simulation.Settings.Cvars.VolumeUi);
        _maxVoices = Math.Clamp(Cvars.Int(Simulation.Settings.Cvars.SoundVoices), 1, WorldPoolCapacity);

        int prevWorldMax = _worldPool.MaxVoices;
        _worldPool.SetMaxVoices(_maxVoices);
        if (_maxVoices < prevWorldMax && _playersBuilt)
        {
            for (int i = _maxVoices; i < prevWorldMax; i++)
            {
                ClearEvictedOwnership(i);
                _worldPlayers[i].Stop();
            }
        }

        int localLimit = Math.Clamp(_maxVoices, 1, LocalPoolCapacity);
        int prevLocalMax = _localPool.MaxVoices;
        _localPool.SetMaxVoices(localLimit);
        if (localLimit < prevLocalMax && _playersBuilt)
        {
            for (int i = localLimit; i < prevLocalMax; i++)
                _localPlayers[i].Stop();
        }

        if (!_enabled)
        {
            StopAllVoices(clearStreams: false);
            return;
        }

        UpdateActiveVolumes();
    }

    void UpdateActiveVolumes()
    {
        if (!_playersBuilt)
            return;

        for (int i = 0; i < _worldPool.MaxVoices; i++)
        {
            var player = _worldPlayers[i];
            if (!player.Playing)
                continue;
            var mix = _worldMix[i];
            player.VolumeDb = AudioMixMath.EffectiveDb(_enabled, _masterVolume, CategoryVolume(mix.Category), mix.BaseGain);
        }

        for (int i = 0; i < _localPool.MaxVoices; i++)
        {
            var player = _localPlayers[i];
            if (!player.Playing)
                continue;
            var mix = _localMix[i];
            player.VolumeDb = AudioMixMath.EffectiveDb(_enabled, _masterVolume, CategoryVolume(mix.Category), mix.BaseGain);
        }
    }

    bool StopAllVoices(bool clearStreams)
    {
        bool anyPlaying = false;
        _drillSlot = -1;
        _drillGen = 0;
        _thrusterByObject.Clear();
        Array.Clear(_thrusterSlots);

        if (_playersBuilt)
        {
            for (int i = 0; i < WorldPoolCapacity; i++)
            {
                if (IsInstanceValid(_worldPlayers[i]))
                {
                    if (_worldPlayers[i].Playing)
                        anyPlaying = true;
                    _worldPlayers[i].Stop();
                    if (clearStreams)
                        _worldPlayers[i].Stream = null;
                }
            }
            for (int i = 0; i < LocalPoolCapacity; i++)
            {
                if (IsInstanceValid(_localPlayers[i]))
                {
                    if (_localPlayers[i].Playing)
                        anyPlaying = true;
                    _localPlayers[i].Stop();
                    if (clearStreams)
                        _localPlayers[i].Stream = null;
                }
            }
        }

        _worldPool.Reset();
        _localPool.Reset();
        if (anyPlaying)
            _lastAudioActivitySeconds = NowSeconds;
        return anyPlaying;
    }

    /// <summary>
    /// Allows the audio thread to run at least one full mix step after stopping players at shutdown so
    /// <see cref="AudioServer"/> sweeps stopped <see cref="AudioStreamPlayback"/> instances before exit leak checks.
    /// </summary>
    static void WaitForAudioMixDrain()
    {
        double prev = AudioServer.GetTimeSinceLastMix();
        int mixSteps = 0;
        ulong deadlineMs = Time.GetTicksMsec() + 120;
        while (mixSteps < 2 && Time.GetTicksMsec() < deadlineMs)
        {
            System.Threading.Thread.Sleep(5);
            double cur = AudioServer.GetTimeSinceLastMix();
            if (cur < prev)
                mixSteps++;
            prev = cur;
        }
    }

    void StopAllThrusters()
    {
        for (int i = 0; i < WorldPoolCapacity; i++)
        {
            ref var slot = ref _thrusterSlots[i];
            if (slot.Owner is null)
                continue;
            if (_worldPool.Release(i, slot.Generation) && _playersBuilt)
            {
                _worldPlayers[i].Stop();
                _lastAudioActivitySeconds = NowSeconds;
            }
            slot = default;
        }
        _thrusterByObject.Clear();
    }

    void ClearEvictedOwnership(int slotIndex)
    {
        if (_drillSlot == slotIndex)
        {
            _drillSlot = -1;
            _drillGen = 0;
        }
        ref var thrusterSlot = ref _thrusterSlots[slotIndex];
        if (thrusterSlot.Owner is { } owner)
        {
            _thrusterByObject.Remove(owner);
            thrusterSlot = default;
        }
    }

    float CategoryVolume(SoundCategory category) =>
        category == SoundCategory.Ui ? _uiVolume : _effectsVolume;

    Vector3 ListenerPosition() =>
        GetViewport()?.GetCamera3D() is { } cam && IsInstanceValid(cam) ? cam.GlobalPosition : Vector3.Zero;

    static float ClampPitch(float pitch) =>
        float.IsFinite(pitch) ? Math.Clamp(pitch, 0.25f, 3.0f) : 1.0f;
}
