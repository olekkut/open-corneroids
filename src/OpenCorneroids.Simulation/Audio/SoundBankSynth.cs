// Ours: the original game has no audio; all sound effects are procedurally synthesized in code with zero external samples.

namespace OpenCorneroids.Simulation.Audio;

/// <summary>
/// Deterministic procedural 16-bit mono PCM sound bank synthesiser covering every gameplay and UI cue.
/// All synthesis is Godot-free and reproducible for a given seed and sample rate.
/// </summary>
public static class SoundBankSynth
{
    /// <summary>Default master seed for deterministic cue synthesis.</summary>
    public const uint DefaultSeed = 0x51A7_C0DEu;

    /// <summary>Derives an independent deterministic seed for a specific cue and optional variant index.</summary>
    public static uint DeriveCueSeed(uint baseSeed, SoundCue cue, int variant = 0)
    {
        unchecked
        {
            uint h = baseSeed ^ 0x9E3779B9u;
            h = (h ^ (uint)((int)cue + 1)) * 0x85EBCA6Bu;
            h = (h ^ (uint)variant) * 0xC2B2AE35u;
            h ^= h >> 16;
            return h == 0u ? 1u : h;
        }
    }

    /// <summary>Synthesizes the entire default cue catalog using deterministic per-cue seeds.</summary>
    public static IReadOnlyDictionary<SoundCue, PcmClip> SynthesizeDefaultBank(
        uint seed = DefaultSeed,
        int sampleRate = AudioDsp.DefaultSampleRate)
    {
        int sr = AudioDsp.ValidateSampleRate(sampleRate);
        var bank = new Dictionary<SoundCue, PcmClip>(SoundCueCatalog.Count);
        foreach (var meta in SoundCueCatalog.All)
        {
            uint cueSeed = DeriveCueSeed(seed, meta.Cue);
            bank[meta.Cue] = Synthesize(meta.Cue, cueSeed, sr);
        }
        return bank;
    }

    /// <summary>Synthesizes a named <see cref="SoundCue"/> into a 16-bit mono <see cref="PcmClip"/>.</summary>
    public static PcmClip Synthesize(
        SoundCue cue,
        uint seed = DefaultSeed,
        int sampleRate = AudioDsp.DefaultSampleRate)
    {
        int sr = AudioDsp.ValidateSampleRate(sampleRate);
        return cue switch
        {
            SoundCue.HandWeaponShot => SynthesizeWeaponShot(
                WeaponSoundProfile.PresetForProjectileId(1, reloadMs: 400, isShipGun: false), seed, sr),
            SoundCue.ShipGunShot => SynthesizeWeaponShot(
                WeaponSoundProfile.PresetForProjectileId(4, reloadMs: 300, isShipGun: true), seed, sr),
            SoundCue.ScavengerBolt => SynthesizeScavengerBolt(seed, sr),
            SoundCue.ProjectileImpact => SynthesizeProjectileImpact(seed, sr),
            SoundCue.BlockBreak => SynthesizeBlockBreak(seed, sr),
            SoundCue.DrillLoop => SynthesizeDrillLoop(seed, sr),
            SoundCue.DrillTooWeak => SynthesizeDrillTooWeak(seed, sr),
            SoundCue.BlockPlace => SynthesizeBlockPlace(seed, sr),
            SoundCue.ItemPickup => SynthesizeItemPickup(seed, sr),
            SoundCue.Craft => SynthesizeCraft(seed, sr),
            SoundCue.ThrusterLoop => SynthesizeThrusterLoop(ThrusterSoundProfile.FromForce(60f), seed, sr),
            SoundCue.DoorMove => SynthesizeDoorMove(seed, sr),
            SoundCue.CreatureBite => SynthesizeCreatureBite(seed, sr),
            SoundCue.EggHatch => SynthesizeEggHatch(seed, sr),
            SoundCue.PlayerDamage => SynthesizePlayerDamage(seed, sr),
            SoundCue.Heartbeat => SynthesizeHeartbeat(seed, sr),
            SoundCue.PlayerDeath => SynthesizePlayerDeath(seed, sr),
            SoundCue.UiClick => SynthesizeUiClick(seed, sr),
            _ => throw new ArgumentOutOfRangeException(nameof(cue), cue, "Unknown sound cue."),
        };
    }

    /// <summary>
    /// Synthesizes a weapon or ship cannon shot tailored to <paramref name="profile"/> (pitch, body, resonance,
    /// transient snap, and duration derived from projectile/weapon stats).
    /// </summary>
    public static PcmClip SynthesizeWeaponShot(
        WeaponSoundProfile profile,
        uint seed = DefaultSeed,
        int sampleRate = AudioDsp.DefaultSampleRate)
    {
        int sr = AudioDsp.ValidateSampleRate(sampleRate);
        float duration = Math.Clamp(float.IsFinite(profile.DurationSeconds) ? profile.DurationSeconds : 0.16f, 0.06f, 0.60f);
        int count = Math.Max(1, (int)MathF.Round(duration * sr));
        var buf = new float[count];

        var rng = new SynthRng(seed ^ (uint)profile.VariantKey);
        var coreSawOsc = new PhaseOscillator();
        var coreSineOsc = new PhaseOscillator();
        var subOsc = new PhaseOscillator();
        var fmModOsc = new PhaseOscillator();

        float startHz = Math.Clamp(float.IsFinite(profile.BasePitchHz) ? profile.BasePitchHz : 600f, 80f, 2000f);
        float endHz = Math.Clamp(float.IsFinite(profile.EndPitchHz) ? profile.EndPitchHz : startHz * 0.25f, 28f, startHz);
        float bodyWeight = Math.Clamp(float.IsFinite(profile.BodyWeight) ? profile.BodyWeight : 0.3f, 0f, 1f);
        float grit = Math.Clamp(float.IsFinite(profile.Grit) ? profile.Grit : 0.4f, 0f, 1f);
        float resonance = Math.Clamp(float.IsFinite(profile.Resonance) ? profile.Resonance : 0.3f, 0f, 1f);
        float gain = Math.Clamp(float.IsFinite(profile.Gain) ? profile.Gain : 0.8f, 0.2f, 1f);

        var bodyFilter = BiquadFilter.LowPass(Math.Clamp(startHz * 2.4f, 450f, 4800f), 0.9f + resonance * 1.6f, sr);
        var noiseFilter = BiquadFilter.BandPass(Math.Clamp(startHz * 2.2f, 650f, 4200f), 1.1f, sr);
        var snapFilter = BiquadFilter.HighPass(1400f, 0.7f, sr);

        float attackSec = profile.IsShipGun ? 0.0025f : 0.0015f;
        float coreTau = duration * (0.28f + 0.14f * bodyWeight);
        float subTau = duration * (0.34f + 0.16f * bodyWeight);
        float noiseTau = duration * (0.18f + 0.12f * bodyWeight);

        for (int i = 0; i < count; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;

            // Pitch glides exponentially down for energetic punch; sub layer drops into chest-thump range.
            float pitchCurve = MathF.Pow(u, 0.65f);
            float freq = AudioDsp.GlideExp(startHz, endHz, pitchCurve);
            float subFreq = AudioDsp.GlideExp(MathF.Max(65f, startHz * 0.42f), MathF.Max(32f, endHz * 0.55f), MathF.Pow(u, 0.55f));

            // Resonant FM plasma overtone (prominent on heavy plasma launcher and heavy cannons).
            float fm = fmModOsc.NextSine(freq * 1.52f, sr) * resonance * 0.35f * AudioDsp.ExpDecay(t, duration * 0.35f);
            float coreRaw = coreSawOsc.NextSawtooth(freq * (1f + fm * 0.18f), sr) * 0.55f
                + coreSineOsc.NextSine(freq, sr) * 0.45f;
            float core = bodyFilter.Process(coreRaw) * AudioDsp.ExpDecay(t, coreTau);

            float sub = subOsc.NextSine(subFreq, sr) * AudioDsp.ExpDecay(t, subTau) * (0.35f + 0.65f * bodyWeight);

            float white = rng.NextSigned();
            float blastNoise = noiseFilter.Process(white) * AudioDsp.ExpDecay(t, noiseTau) * (0.30f + 0.45f * grit);
            float transientClick = snapFilter.Process(white) * AudioDsp.ExpDecay(t, 0.0045f) * (0.25f + 0.55f * grit);

            float attackEnv = t < attackSec ? t / attackSec : 1f;
            buf[i] = (core * 0.62f + sub * 0.52f + blastNoise * 0.48f + transientClick * 0.40f) * attackEnv * gain;
        }

        AudioDsp.FadeEdges(buf, fadeInSamples: Math.Max(4, sr / 1000), fadeOutSamples: Math.Max(24, count / 10));
        var pcm = AudioDsp.FinalizeToPcm16(buf, targetPeak: 0.90f, softClipDrive: 1.25f, removeDc: true);
        return new PcmClip(pcm, sr, isLooping: false);
    }

    /// <summary>
    /// Synthesizes a seamless loopable rocket/thruster exhaust roar scaled to <paramref name="profile"/>.
    /// Periodic turbine components are cycle-snapped and noise layers are equal-power circularly crossfaded.
    /// </summary>
    public static PcmClip SynthesizeThrusterLoop(
        ThrusterSoundProfile profile,
        uint seed = DefaultSeed,
        int sampleRate = AudioDsp.DefaultSampleRate)
    {
        int sr = AudioDsp.ValidateSampleRate(sampleRate);
        const float duration = 1.0f;
        int n = Math.Max(64, (int)MathF.Round(duration * sr));
        int overlap = Math.Clamp(n / 6, 32, n / 3);
        int warmup = overlap;

        float rumble = Math.Clamp(float.IsFinite(profile.RumbleWeight) ? profile.RumbleWeight : 0.5f, 0f, 1f);
        float pitchScale = Math.Clamp(float.IsFinite(profile.PitchScale) ? profile.PitchScale : 1.0f, 0.5f, 1.5f);

        var brown = new BrownNoiseGenerator(seed ^ 0x11u, leak: 0.988f, step: 0.14f);
        var pink = new PinkNoiseGenerator(seed ^ 0x22u);

        var rumbleLp = BiquadFilter.LowPass(Math.Clamp((220f - 60f * rumble) * pitchScale, 90f, 420f), 0.85f, sr);
        var jetBp = BiquadFilter.BandPass(Math.Clamp(620f * pitchScale, 250f, 1800f), 0.75f, sr);
        var hissHp = new OnePoleHighPass(950f, sr);

        var extended = new float[n + overlap];
        int totalNoise = warmup + n + overlap;
        for (int i = 0; i < totalNoise; i++)
        {
            float r = rumbleLp.Process(brown.Next()) * (0.65f + 0.50f * rumble);
            float p = pink.Next();
            float jet = jetBp.Process(p) * 0.58f;
            float hiss = hissHp.Process(p) * (0.22f - 0.08f * rumble);
            float sample = r + jet + hiss;
            if (i >= warmup)
                extended[i - warmup] = sample;
        }

        var output = new float[n];
        AudioDsp.LoopCrossfade(extended, output);

        // Add exact integer-cycle combustion undertone after crossfade so amplitude stays steady and boundary is seamless.
        float f1 = AudioDsp.LoopFrequencyHz(56f * pitchScale, n, sr);
        float f2 = AudioDsp.LoopFrequencyHz(112f * pitchScale, n, sr);
        float lfoHz = AudioDsp.LoopFrequencyHz(3.0f, n, sr);
        var osc1 = new PhaseOscillator();
        var osc2 = new PhaseOscillator();
        var lfo = new PhaseOscillator();

        for (int i = 0; i < n; i++)
        {
            float flutter = 0.85f + 0.15f * lfo.NextSine(lfoHz, sr);
            float tone = (osc1.NextSine(f1, sr) * 0.24f + osc2.NextTriangle(f2, sr) * 0.10f) * flutter;
            output[i] = output[i] * 0.88f + tone * (0.45f + 0.55f * rumble);
        }

        var pcm = AudioDsp.FinalizeToPcm16(output, targetPeak: 0.84f, softClipDrive: 1.10f, removeDc: true);
        return new PcmClip(pcm, sr, isLooping: true);
    }

    static PcmClip SynthesizeScavengerBolt(uint seed, int sr)
    {
        const float duration = 0.19f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var mainOsc = new PhaseOscillator();
        var detuneOsc = new PhaseOscillator();
        var warbleOsc = new PhaseOscillator();
        var bp = BiquadFilter.BandPass(1150f, 2.2f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;
            float baseHz = AudioDsp.GlideExp(740f, 185f, MathF.Pow(u, 0.7f));
            float warble = 1f + 0.08f * warbleOsc.NextSine(46f, sr);

            float s1 = mainOsc.NextTriangle(baseHz * warble, sr);
            float s2 = detuneOsc.NextSine(baseHz * 1.49f * warble, sr) * 0.45f;
            float spit = bp.Process(rng.NextSigned()) * AudioDsp.ExpDecay(t, 0.045f) * 0.55f;

            float env = AudioDsp.AttackDecay(t, 0.003f, duration - 0.003f, curve: 1.8f);
            buf[i] = (s1 * 0.58f + s2 * 0.36f + spit) * env;
        }

        AudioDsp.FadeEdges(buf, sr / 500, n / 8);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.88f, 1.2f), sr, isLooping: false);
    }

    static PcmClip SynthesizeProjectileImpact(uint seed, int sr)
    {
        const float duration = 0.125f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var thudOsc = new PhaseOscillator();
        var ping1 = new PhaseOscillator();
        var ping2 = new PhaseOscillator();
        var debrisBp = BiquadFilter.BandPass(1600f, 1.0f, sr);
        var thudLp = new OnePoleLowPass(500f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;

            float thudHz = AudioDsp.GlideExp(210f, 62f, u);
            float thud = thudLp.Process(thudOsc.NextSine(thudHz, sr)) * AudioDsp.ExpDecay(t, 0.032f) * 0.72f;

            float pingEnv = AudioDsp.ExpDecay(t, 0.022f);
            float ping = (ping1.NextSine(1380f, sr) * 0.55f + ping2.NextSine(2240f, sr) * 0.45f) * pingEnv * 0.36f;

            float crack = debrisBp.Process(rng.NextSigned()) * AudioDsp.ExpDecay(t, 0.028f) * 0.65f;
            buf[i] = thud + ping + crack;
        }

        AudioDsp.FadeEdges(buf, Math.Max(4, sr / 1500), n / 6);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.88f, 1.25f), sr, isLooping: false);
    }

    static PcmClip SynthesizeBlockBreak(uint seed, int sr)
    {
        const float duration = 0.32f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var brown = new BrownNoiseGenerator(seed ^ 0x45u, leak: 0.96f, step: 0.24f);
        var thumpOsc = new PhaseOscillator();
        var crumbleBp = BiquadFilter.BandPass(1250f, 0.95f, sr);
        var gritHp = BiquadFilter.HighPass(2100f, 0.8f, sr);

        // Staggered fracture grains simulate a block breaking into rubble.
        ReadOnlySpan<float> grainStarts = [0.000f, 0.032f, 0.075f, 0.125f, 0.185f];
        ReadOnlySpan<float> grainWeights = [1.00f, 0.78f, 0.62f, 0.44f, 0.28f];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;

            float thumpHz = AudioDsp.GlideExp(155f, 44f, MathF.Pow(u, 0.7f));
            float thump = thumpOsc.NextSine(thumpHz, sr) * AudioDsp.ExpDecay(t, 0.065f) * 0.75f;
            float rumble = brown.Next() * AudioDsp.ExpDecay(t, 0.11f) * 0.55f;

            float grainEnv = 0f;
            for (int g = 0; g < grainStarts.Length; g++)
            {
                float dt = t - grainStarts[g];
                if (dt >= 0f)
                    grainEnv += AudioDsp.ExpDecay(dt, 0.022f) * grainWeights[g];
            }

            float white = rng.NextSigned();
            float crackle = crumbleBp.Process(white) * grainEnv * 0.45f;
            float shards = gritHp.Process(white) * grainEnv * 0.24f;

            buf[i] = thump + rumble + crackle + shards;
        }

        AudioDsp.FadeEdges(buf, Math.Max(6, sr / 1000), n / 8);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.90f, 1.25f), sr, isLooping: false);
    }

    static PcmClip SynthesizeDrillLoop(uint seed, int sr)
    {
        // 0.60 s seamless loop fits cleanly inside the original 0.3-0.8 s block drilling time.
        const float duration = 0.60f;
        int n = Math.Max(64, (int)MathF.Round(duration * sr));
        int overlap = Math.Clamp(n / 6, 32, n / 3);
        int warmup = overlap;

        var rng = new SynthRng(seed ^ 0x33u);
        var gritBp = BiquadFilter.BandPass(1750f, 1.35f, sr);
        var bodyLp = new OnePoleLowPass(520f, sr);

        var extended = new float[n + overlap];
        int totalNoise = warmup + n + overlap;
        for (int i = 0; i < totalNoise; i++)
        {
            float w = rng.NextSigned();
            float grit = gritBp.Process(w) * 0.42f;
            float grind = bodyLp.Process(w) * 0.30f;
            if (i >= warmup)
                extended[i - warmup] = grit + grind;
        }

        var output = new float[n];
        AudioDsp.LoopCrossfade(extended, output);

        // Exact integer-cycle motor harmonics and rotary chatter LFO for click-free loop boundaries.
        float motorHz = AudioDsp.LoopFrequencyHz(110f, n, sr);
        float motor2Hz = AudioDsp.LoopFrequencyHz(220f, n, sr);
        float motor3Hz = AudioDsp.LoopFrequencyHz(330f, n, sr);
        float chatterHz = AudioDsp.LoopFrequencyHz(16.6667f, n, sr);

        var osc1 = new PhaseOscillator();
        var osc2 = new PhaseOscillator();
        var osc3 = new PhaseOscillator();
        var chatter = new PhaseOscillator();

        for (int i = 0; i < n; i++)
        {
            float pulse = 0.68f + 0.32f * chatter.NextSine(chatterHz, sr);
            // Smooth continuous waveforms (triangle + sine harmonics) avoid discontinuous jumps at the loop boundary.
            float motor = osc1.NextTriangle(motorHz, sr) * 0.42f
                + osc2.NextTriangle(motor2Hz, sr) * 0.22f
                + osc3.NextSine(motor3Hz, sr) * 0.14f;
            output[i] = (motor * 0.62f + output[i] * 0.78f) * pulse;
        }

        var pcm = AudioDsp.FinalizeToPcm16(output, targetPeak: 0.85f, softClipDrive: 1.15f, removeDc: true);
        return new PcmClip(pcm, sr, isLooping: true);
    }

    static PcmClip SynthesizeDrillTooWeak(uint seed, int sr)
    {
        const float duration = 0.18f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var m1 = new PhaseOscillator();
        var m2 = new PhaseOscillator();
        var m3 = new PhaseOscillator();
        var sparkHp = BiquadFilter.HighPass(2800f, 1.0f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            // Inharmonic metallic deflection partials + crisp spark burst.
            float ring = m1.NextSine(1920f, sr) * AudioDsp.ExpDecay(t, 0.048f) * 0.45f
                + m2.NextSine(2860f, sr) * AudioDsp.ExpDecay(t, 0.036f) * 0.35f
                + m3.NextSine(4110f, sr) * AudioDsp.ExpDecay(t, 0.022f) * 0.22f;
            float spark = sparkHp.Process(rng.NextSigned()) * AudioDsp.ExpDecay(t, 0.016f) * 0.42f;
            buf[i] = ring + spark;
        }

        AudioDsp.FadeEdges(buf, Math.Max(4, sr / 1500), n / 6);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.84f, 1.1f), sr, isLooping: false);
    }

    static PcmClip SynthesizeBlockPlace(uint seed, int sr)
    {
        const float duration = 0.13f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var thudOsc = new PhaseOscillator();
        var latchOsc = new PhaseOscillator();
        var clickBp = BiquadFilter.BandPass(1850f, 1.6f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;

            float thudHz = AudioDsp.GlideExp(215f, 76f, MathF.Min(1f, u * 1.5f));
            float thud = thudOsc.NextSine(thudHz, sr) * AudioDsp.ExpDecay(t, 0.028f) * 0.78f;

            // Secondary mechanical lock click 22 ms after placement contact.
            float dtLatch = t - 0.022f;
            float latch = 0f;
            if (dtLatch >= 0f)
            {
                float env = AudioDsp.ExpDecay(dtLatch, 0.014f);
                latch = (latchOsc.NextTriangle(940f, sr) * 0.42f + clickBp.Process(rng.NextSigned()) * 0.52f) * env;
            }

            buf[i] = thud + latch;
        }

        AudioDsp.FadeEdges(buf, Math.Max(4, sr / 1500), n / 6);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.88f, 1.15f), sr, isLooping: false);
    }

    static PcmClip SynthesizeItemPickup(uint seed, int sr)
    {
        const float duration = 0.18f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        // Subtle deterministic phase nudge keeps seed meaningful while preserving crisp chime.
        var rng = new SynthRng(seed);
        var note1 = new PhaseOscillator(rng.NextFloat() * 0.02);
        var note2 = new PhaseOscillator();
        var harmonic = new PhaseOscillator();

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float n1Env = AudioDsp.AttackDecay(t, 0.004f, 0.085f, curve: 1.7f);
            float s1 = note1.NextSine(659.25f, sr) * n1Env * 0.58f;

            float t2 = t - 0.052f;
            float s2 = 0f;
            if (t2 >= 0f)
            {
                float n2Env = AudioDsp.AttackDecay(t2, 0.004f, 0.120f, curve: 1.8f);
                s2 = (note2.NextSine(987.77f, sr) * 0.62f + harmonic.NextTriangle(1975.53f, sr) * 0.16f) * n2Env;
            }

            buf[i] = s1 + s2;
        }

        AudioDsp.FadeEdges(buf, Math.Max(6, sr / 1000), n / 6);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.82f, 1.05f), sr, isLooping: false);
    }

    static PcmClip SynthesizeCraft(uint seed, int sr)
    {
        const float duration = 0.32f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var clackOsc = new PhaseOscillator();
        var n1 = new PhaseOscillator();
        var n2 = new PhaseOscillator();
        var n3 = new PhaseOscillator();
        var hissBp = BiquadFilter.BandPass(2200f, 1.5f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;

            // Initial mechanical fabrication lock-clack.
            float clackHz = AudioDsp.GlideExp(280f, 105f, MathF.Min(1f, t / 0.055f));
            float mech = clackOsc.NextSine(clackHz, sr) * AudioDsp.ExpDecay(t, 0.024f) * 0.50f
                + hissBp.Process(rng.NextSigned()) * AudioDsp.ExpDecay(t, 0.020f) * 0.35f;

            // Warm ascending major triad confirmation chime (C5 -> E5 -> G5).
            float chime = 0f;
            if (t >= 0.045f)
                chime += n1.NextSine(523.25f, sr) * AudioDsp.AttackDecay(t - 0.045f, 0.004f, 0.14f, 1.7f) * 0.42f;
            if (t >= 0.095f)
                chime += n2.NextSine(659.25f, sr) * AudioDsp.AttackDecay(t - 0.095f, 0.004f, 0.15f, 1.7f) * 0.44f;
            if (t >= 0.145f)
                chime += n3.NextTriangle(783.99f, sr) * AudioDsp.AttackDecay(t - 0.145f, 0.004f, 0.17f, 1.8f) * 0.48f;

            buf[i] = mech + chime;
        }

        AudioDsp.FadeEdges(buf, Math.Max(6, sr / 1000), n / 8);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.86f, 1.1f), sr, isLooping: false);
    }

    static PcmClip SynthesizeDoorMove(uint seed, int sr)
    {
        // Iron blast door travels distance 2 at speed 4 -> 0.5 s travel (as in the original).
        const float duration = 0.50f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var pink = new PinkNoiseGenerator(seed ^ 0x77u);
        var motorOsc = new PhaseOscillator();
        var motorSubOsc = new PhaseOscillator();
        var clunkOsc = new PhaseOscillator();
        var hissBp = BiquadFilter.BandPass(2400f, 1.2f, sr);
        var railBp = BiquadFilter.BandPass(680f, 1.4f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;

            // Pneumatic release puff at start.
            float puff = hissBp.Process(rng.NextSigned()) * AudioDsp.ExpDecay(t, 0.032f) * 0.52f;

            // Hydraulic slide body across 0.02..0.44 s.
            float slideEnv = AudioDsp.Adsr(t, attackSec: 0.035f, decaySec: 0.04f, sustainLevel: 0.85f,
                releaseStartSec: 0.40f, releaseSec: 0.07f);
            float motorHz = AudioDsp.GlideLinear(132f, 168f, MathF.Min(1f, t / 0.25f));
            float motor = (motorOsc.NextTriangle(motorHz, sr) * 0.34f + motorSubOsc.NextSine(motorHz * 0.5f, sr) * 0.22f) * slideEnv;
            float rail = railBp.Process(pink.Next()) * slideEnv * 0.55f;

            // Heavy metallic end-stop latch clunk at ~0.43 s.
            float clunk = 0f;
            float dtClunk = t - 0.425f;
            if (dtClunk >= 0f)
            {
                float clunkHz = AudioDsp.GlideExp(165f, 56f, MathF.Min(1f, dtClunk / 0.06f));
                clunk = clunkOsc.NextSine(clunkHz, sr) * AudioDsp.ExpDecay(dtClunk, 0.026f) * 0.72f;
            }

            buf[i] = puff + motor + rail + clunk;
        }

        AudioDsp.FadeEdges(buf, Math.Max(8, sr / 800), n / 12);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.86f, 1.15f), sr, isLooping: false);
    }

    static PcmClip SynthesizeCreatureBite(uint seed, int sr)
    {
        const float duration = 0.24f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var growlOsc = new PhaseOscillator();
        var fmOsc = new PhaseOscillator();
        var crunchBp = BiquadFilter.BandPass(1500f, 1.3f, sr);
        var hissBp = BiquadFilter.BandPass(2200f, 2.0f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;

            // Update hiss center downward in periodic steps for organic sweeping rasp.
            if ((i & 31) == 0)
                hissBp.SetBandPass(AudioDsp.GlideExp(2700f, 880f, u), 1.9f, sr);

            float growlHz = AudioDsp.GlideExp(245f, 96f, u);
            float fm = fmOsc.NextSine(72f, sr) * 0.45f;
            float growl = growlOsc.NextSawtooth(growlHz * (1f + fm * 0.25f), sr)
                * AudioDsp.AttackDecay(t, 0.005f, 0.19f, curve: 1.5f) * 0.42f;

            // Double jaw-snap crunch transients at 0 ms and 42 ms.
            float snapEnv = AudioDsp.ExpDecay(t, 0.018f)
                + (t >= 0.042f ? AudioDsp.ExpDecay(t - 0.042f, 0.020f) * 0.75f : 0f);
            float w = rng.NextSigned();
            float crunch = crunchBp.Process(w) * snapEnv * 0.62f;
            float hiss = hissBp.Process(w) * AudioDsp.AttackDecay(t, 0.015f, duration - 0.015f, 1.3f) * 0.48f;

            buf[i] = growl + crunch + hiss;
        }

        AudioDsp.FadeEdges(buf, Math.Max(6, sr / 1000), n / 8);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.88f, 1.25f), sr, isLooping: false);
    }

    static PcmClip SynthesizeEggHatch(uint seed, int sr)
    {
        const float duration = 0.48f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var popOsc = new PhaseOscillator();
        var buzzLfo = new PhaseOscillator();
        var crackBp = BiquadFilter.BandPass(2300f, 1.8f, sr);
        var chitterBp = BiquadFilter.BandPass(2650f, 2.1f, sr);

        ReadOnlySpan<float> crackTimes = [0.000f, 0.052f, 0.115f];
        ReadOnlySpan<float> crackGains = [0.90f, 0.75f, 1.00f];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float w = rng.NextSigned();

            // Shell fracture cracks.
            float crackEnv = 0f;
            for (int c = 0; c < crackTimes.Length; c++)
            {
                float dt = t - crackTimes[c];
                if (dt >= 0f)
                    crackEnv += AudioDsp.ExpDecay(dt, 0.016f) * crackGains[c];
            }
            float cracks = crackBp.Process(w) * crackEnv * 0.65f;

            // Wet organic rupture pop around 0.10..0.22 s.
            float pop = 0f;
            float dtPop = t - 0.105f;
            if (dtPop >= 0f && dtPop < 0.12f)
            {
                float popHz = AudioDsp.GlideExp(135f, 360f, dtPop / 0.12f);
                pop = popOsc.NextSine(popHz, sr) * AudioDsp.AttackDecay(dtPop, 0.004f, 0.11f, 2.0f) * 0.58f;
            }

            // Emerging creature hiss with rapid insectoid tremor.
            float chitter = 0f;
            float dtChitter = t - 0.12f;
            if (dtChitter >= 0f)
            {
                float tremor = 0.55f + 0.45f * buzzLfo.NextSine(29f, sr);
                float env = AudioDsp.AttackDecay(dtChitter, 0.035f, duration - 0.155f, curve: 1.4f);
                chitter = chitterBp.Process(w) * env * tremor * 0.62f;
            }

            buf[i] = cracks + pop + chitter;
        }

        AudioDsp.FadeEdges(buf, Math.Max(6, sr / 1000), n / 8);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.88f, 1.2f), sr, isLooping: false);
    }

    static PcmClip SynthesizePlayerDamage(uint seed, int sr)
    {
        const float duration = 0.26f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var thudOsc = new PhaseOscillator();
        var alertOsc = new PhaseOscillator();
        var impactLp = new OnePoleLowPass(620f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;

            // Suit hull impact thud + muffled crunch.
            float thudHz = AudioDsp.GlideExp(148f, 44f, MathF.Min(1f, t / 0.12f));
            float impact = thudOsc.NextSine(thudHz, sr) * AudioDsp.ExpDecay(t, 0.048f) * 0.78f
                + impactLp.Process(rng.NextSigned()) * AudioDsp.ExpDecay(t, 0.032f) * 0.42f;

            // Two-tone suit warning beep (high -> low).
            float alert = 0f;
            if (t >= 0.030f && t < 0.115f)
            {
                float env = AudioDsp.AttackDecay(t - 0.030f, 0.004f, 0.081f, 1.3f);
                alert = alertOsc.NextTriangle(880f, sr) * env * 0.34f;
            }
            else if (t >= 0.125f && t < 0.245f)
            {
                float env = AudioDsp.AttackDecay(t - 0.125f, 0.004f, 0.116f, 1.5f);
                alert = alertOsc.NextTriangle(640f, sr) * env * 0.32f;
            }

            buf[i] = impact + alert;
        }

        AudioDsp.FadeEdges(buf, Math.Max(6, sr / 1000), n / 8);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.90f, 1.2f), sr, isLooping: false);
    }

    static PcmClip SynthesizeHeartbeat(uint seed, int sr)
    {
        // ~0.95 s cycle matching a ~1 s low-health lub-dub cadence; quiet ends work both one-shot and looped.
        const float duration = 0.95f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var lubOsc = new PhaseOscillator(rng.NextFloat() * 0.01);
        var dubOsc = new PhaseOscillator();
        var lp = new OnePoleLowPass(180f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float sample = 0f;

            // "Lub" beat (0.04..0.19 s).
            float dt1 = t - 0.04f;
            if (dt1 >= 0f && dt1 < 0.16f)
            {
                float hz = AudioDsp.GlideExp(82f, 40f, dt1 / 0.16f);
                float env = AudioDsp.AttackDecay(dt1, 0.012f, 0.148f, curve: 2.2f);
                sample += lubOsc.NextSine(hz, sr) * env * 0.92f;
            }

            // "Dub" beat (0.24..0.37 s), slightly higher and tighter.
            float dt2 = t - 0.24f;
            if (dt2 >= 0f && dt2 < 0.13f)
            {
                float hz = AudioDsp.GlideExp(98f, 48f, dt2 / 0.13f);
                float env = AudioDsp.AttackDecay(dt2, 0.010f, 0.120f, curve: 2.4f);
                sample += dubOsc.NextSine(hz, sr) * env * 0.68f;
            }

            buf[i] = lp.Process(sample);
        }

        AudioDsp.FadeEdges(buf, Math.Max(8, sr / 500), Math.Max(16, sr / 200));
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.85f, 1.05f), sr, isLooping: false);
    }

    static PcmClip SynthesizePlayerDeath(uint seed, int sr)
    {
        const float duration = 0.85f;
        int n = (int)MathF.Round(duration * sr);
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var brown = new BrownNoiseGenerator(seed ^ 0x99u, leak: 0.98f, step: 0.18f);
        var burstOsc = new PhaseOscillator();
        var whineSawOsc = new PhaseOscillator();
        var whineSubOsc = new PhaseOscillator();
        var sputterOsc = new PhaseOscillator();
        var whineLp = BiquadFilter.LowPass(1400f, 1.3f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;

            // Initial rupture burst.
            float burstHz = AudioDsp.GlideExp(150f, 38f, MathF.Min(1f, t / 0.22f));
            float burst = burstOsc.NextSine(burstHz, sr) * AudioDsp.ExpDecay(t, 0.095f) * 0.72f
                + (brown.Next() * 0.55f + rng.NextSigned() * 0.18f) * AudioDsp.ExpDecay(t, 0.12f) * 0.65f;

            // Suit power-down descending whine with failing sputter modulation.
            float dtWhine = t - 0.05f;
            float whine = 0f;
            if (dtWhine >= 0f)
            {
                float wu = MathF.Min(1f, dtWhine / (duration - 0.05f));
                float whineHz = AudioDsp.GlideExp(620f, 52f, MathF.Pow(wu, 0.85f));
                float sputter = 0.72f + 0.28f * sputterOsc.NextSine(AudioDsp.GlideLinear(18f, 5f, wu), sr);
                float raw = whineSawOsc.NextSawtooth(whineHz, sr) * 0.45f + whineSubOsc.NextSine(whineHz * 0.5f, sr) * 0.55f;
                float env = AudioDsp.AttackDecay(dtWhine, 0.02f, duration - 0.07f, curve: 1.4f);
                whine = whineLp.Process(raw) * env * sputter * 0.65f;
            }

            buf[i] = burst + whine;
        }

        AudioDsp.FadeEdges(buf, Math.Max(8, sr / 800), n / 10);
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.90f, 1.25f), sr, isLooping: false);
    }

    static PcmClip SynthesizeUiClick(uint seed, int sr)
    {
        const float duration = 0.045f;
        int n = Math.Max(16, (int)MathF.Round(duration * sr));
        var buf = new float[n];

        var rng = new SynthRng(seed);
        var pipOsc = new PhaseOscillator();
        var clickHp = BiquadFilter.HighPass(1800f, 0.8f, sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;
            float pipHz = AudioDsp.GlideExp(1420f, 780f, MathF.Min(1f, u * 1.4f));
            float pip = pipOsc.NextSine(pipHz, sr) * AudioDsp.AttackDecay(t, 0.0012f, 0.028f, curve: 2.2f) * 0.68f;
            float tick = clickHp.Process(rng.NextSigned()) * AudioDsp.ExpDecay(t, 0.0025f) * 0.30f;
            buf[i] = pip + tick;
        }

        AudioDsp.FadeEdges(buf, Math.Max(4, sr / 2500), Math.Max(12, n / 5));
        return new PcmClip(AudioDsp.FinalizeToPcm16(buf, 0.78f, 1.05f), sr, isLooping: false);
    }
}
