// Ours: the original game has no audio; all DSP primitives are procedurally implemented in code.

namespace OpenCorneroids.Simulation.Audio;

/// <summary>Oscillator waveform shapes supported by <see cref="PhaseOscillator"/>.</summary>
public enum Waveform
{
    Sine = 0,
    Triangle = 1,
    Sawtooth = 2,
    Square = 3,
}

/// <summary>
/// Deterministic PRNG (Xorshift64* with SplitMix64 seeding) for procedural audio synthesis.
/// The same seed always produces the exact same sequence across runs and platforms.
/// </summary>
public struct SynthRng
{
    ulong state;

    public SynthRng(uint seed) : this((ulong)seed) { }

    public SynthRng(ulong seed)
    {
        // SplitMix64 avalanche guarantees a non-zero initial state even when seed is 0.
        ulong z = seed + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        state = z ^ (z >> 31);
        if (state == 0)
            state = 0x2545F4914F6CDD1DUL;
    }

    public uint NextUInt()
    {
        ulong x = state;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        state = x;
        return (uint)((x * 0x2545F4914F6CDD1DUL) >> 32);
    }

    /// <summary>Uniform float in [0, 1).</summary>
    public float NextFloat() => (NextUInt() >> 8) * (1f / 16777216f);

    /// <summary>Uniform signed white noise sample in [-1, 1].</summary>
    public float NextSigned() => NextFloat() * 2f - 1f;

    /// <summary>Alias for <see cref="NextSigned"/>.</summary>
    public float NextWhiteNoise() => NextSigned();
}

/// <summary>
/// Phase-accumulated oscillator so frequency sweeps glide smoothly without phase discontinuities or clicks.
/// </summary>
public struct PhaseOscillator
{
    double phase;

    public PhaseOscillator(double initialPhase01 = 0.0)
    {
        phase = double.IsFinite(initialPhase01) ? initialPhase01 - Math.Floor(initialPhase01) : 0.0;
    }

    /// <summary>Current normalized phase in [0, 1).</summary>
    public double Phase => phase;

    public void Reset(double phase01 = 0.0)
    {
        phase = double.IsFinite(phase01) ? phase01 - Math.Floor(phase01) : 0.0;
    }

    /// <summary>Advances the oscillator by one sample at <paramref name="frequencyHz"/> and evaluates <paramref name="waveform"/>.</summary>
    public float Next(Waveform waveform, float frequencyHz, int sampleRate, float pulseWidth = 0.5f)
    {
        float value = AudioDsp.EvaluateWaveform(waveform, (float)phase, pulseWidth);
        Advance(frequencyHz, sampleRate);
        return value;
    }

    public float NextSine(float frequencyHz, int sampleRate)
    {
        float value = MathF.Sin((float)(phase * AudioDsp.TwoPi));
        Advance(frequencyHz, sampleRate);
        return value;
    }

    public float NextTriangle(float frequencyHz, int sampleRate) => Next(Waveform.Triangle, frequencyHz, sampleRate);

    public float NextSawtooth(float frequencyHz, int sampleRate) => Next(Waveform.Sawtooth, frequencyHz, sampleRate);

    public float NextSquare(float frequencyHz, int sampleRate, float pulseWidth = 0.5f) =>
        Next(Waveform.Square, frequencyHz, sampleRate, pulseWidth);

    void Advance(float frequencyHz, int sampleRate)
    {
        if (!float.IsFinite(frequencyHz) || sampleRate <= 0)
            return;
        double next = phase + frequencyHz / (double)sampleRate;
        phase = next - Math.Floor(next);
    }
}

/// <summary>
/// Paul Kellet 7-stage economy pink-noise filter (approximate -3 dB/octave roll-off) backed by <see cref="SynthRng"/>.
/// </summary>
public struct PinkNoiseGenerator
{
    SynthRng rng;
    float b0, b1, b2, b3, b4, b5, b6;

    public PinkNoiseGenerator(uint seed)
    {
        rng = new SynthRng(seed);
        b0 = b1 = b2 = b3 = b4 = b5 = b6 = 0f;
    }

    public float Next()
    {
        float white = rng.NextSigned();
        b0 = 0.99886f * b0 + white * 0.0555179f;
        b1 = 0.99332f * b1 + white * 0.0750759f;
        b2 = 0.96900f * b2 + white * 0.1538520f;
        b3 = 0.86650f * b3 + white * 0.3104856f;
        b4 = 0.55000f * b4 + white * 0.5329522f;
        b5 = -0.7616f * b5 - white * 0.0168980f;
        float pink = b0 + b1 + b2 + b3 + b4 + b5 + b6 + white * 0.5362f;
        b6 = white * 0.115926f;
        return Math.Clamp(pink * 0.11f, -1f, 1f);
    }
}

/// <summary>
/// Leaky-integrator brown noise generator (-6 dB/octave low-frequency rumble) backed by <see cref="SynthRng"/>.
/// </summary>
public struct BrownNoiseGenerator
{
    SynthRng rng;
    float value;
    readonly float leak;
    readonly float step;

    public BrownNoiseGenerator(uint seed, float leak = 0.985f, float step = 0.12f)
    {
        rng = new SynthRng(seed);
        this.leak = float.IsFinite(leak) ? Math.Clamp(leak, 0.5f, 0.9995f) : 0.985f;
        this.step = float.IsFinite(step) ? Math.Clamp(step, 0.01f, 0.5f) : 0.12f;
        value = 0f;
    }

    public float Next()
    {
        value = Math.Clamp(value * leak + rng.NextSigned() * step, -1f, 1f);
        return value;
    }
}

/// <summary>Simple one-pole low-pass filter.</summary>
public struct OnePoleLowPass
{
    float alpha;
    float state;

    public OnePoleLowPass(float cutoffHz, int sampleRate)
    {
        state = 0f;
        alpha = ComputeAlpha(cutoffHz, sampleRate);
    }

    public void SetCutoff(float cutoffHz, int sampleRate) => alpha = ComputeAlpha(cutoffHz, sampleRate);

    public void Reset() => state = 0f;

    public float Process(float input)
    {
        if (!float.IsFinite(input))
            input = 0f;
        state += alpha * (input - state);
        return state;
    }

    static float ComputeAlpha(float cutoffHz, int sampleRate)
    {
        if (!float.IsFinite(cutoffHz) || cutoffHz <= 0f || sampleRate <= 0)
            return 0f;
        float clamped = Math.Clamp(cutoffHz, 1f, sampleRate * 0.49f);
        float a = 1f - MathF.Exp((float)(-AudioDsp.TwoPi * clamped / sampleRate));
        return Math.Clamp(a, 0f, 1f);
    }
}

/// <summary>Simple one-pole high-pass filter (also useful for DC blocking).</summary>
public struct OnePoleHighPass
{
    float alpha;
    float prevInput;
    float prevOutput;

    public OnePoleHighPass(float cutoffHz, int sampleRate)
    {
        prevInput = 0f;
        prevOutput = 0f;
        alpha = ComputeAlpha(cutoffHz, sampleRate);
    }

    public void SetCutoff(float cutoffHz, int sampleRate) => alpha = ComputeAlpha(cutoffHz, sampleRate);

    public void Reset()
    {
        prevInput = 0f;
        prevOutput = 0f;
    }

    public float Process(float input)
    {
        if (!float.IsFinite(input))
            input = 0f;
        float output = alpha * (prevOutput + input - prevInput);
        prevInput = input;
        prevOutput = output;
        return output;
    }

    static float ComputeAlpha(float cutoffHz, int sampleRate)
    {
        if (!float.IsFinite(cutoffHz) || cutoffHz <= 0f || sampleRate <= 0)
            return 1f;
        float clamped = Math.Clamp(cutoffHz, 1f, sampleRate * 0.49f);
        float rc = 1f / (float)(AudioDsp.TwoPi * clamped);
        float dt = 1f / sampleRate;
        return rc / (rc + dt);
    }
}

/// <summary>
/// Direct Form II Transposed biquad filter supporting low-pass, high-pass, and constant-peak band-pass modes.
/// </summary>
public struct BiquadFilter
{
    float b0, b1, b2;
    float a1, a2;
    float z1, z2;

    public static BiquadFilter LowPass(float cutoffHz, float q, int sampleRate)
    {
        var filter = new BiquadFilter();
        filter.SetLowPass(cutoffHz, q, sampleRate);
        return filter;
    }

    public static BiquadFilter HighPass(float cutoffHz, float q, int sampleRate)
    {
        var filter = new BiquadFilter();
        filter.SetHighPass(cutoffHz, q, sampleRate);
        return filter;
    }

    public static BiquadFilter BandPass(float centerHz, float q, int sampleRate)
    {
        var filter = new BiquadFilter();
        filter.SetBandPass(centerHz, q, sampleRate);
        return filter;
    }

    public void Reset()
    {
        z1 = 0f;
        z2 = 0f;
    }

    public void SetLowPass(float cutoffHz, float q, int sampleRate)
    {
        if (!PrepareOmega(cutoffHz, q, sampleRate, out float cosW0, out float alpha))
        {
            SetBypass();
            return;
        }
        float a0 = 1f + alpha;
        float invA0 = 1f / a0;
        b0 = ((1f - cosW0) * 0.5f) * invA0;
        b1 = (1f - cosW0) * invA0;
        b2 = b0;
        a1 = (-2f * cosW0) * invA0;
        a2 = (1f - alpha) * invA0;
    }

    public void SetHighPass(float cutoffHz, float q, int sampleRate)
    {
        if (!PrepareOmega(cutoffHz, q, sampleRate, out float cosW0, out float alpha))
        {
            SetBypass();
            return;
        }
        float a0 = 1f + alpha;
        float invA0 = 1f / a0;
        b0 = ((1f + cosW0) * 0.5f) * invA0;
        b1 = -(1f + cosW0) * invA0;
        b2 = b0;
        a1 = (-2f * cosW0) * invA0;
        a2 = (1f - alpha) * invA0;
    }

    public void SetBandPass(float centerHz, float q, int sampleRate)
    {
        if (!PrepareOmega(centerHz, q, sampleRate, out float cosW0, out float alpha))
        {
            SetBypass();
            return;
        }
        float a0 = 1f + alpha;
        float invA0 = 1f / a0;
        // Constant 0 dB peak gain band-pass: b0 = alpha, b1 = 0, b2 = -alpha.
        b0 = alpha * invA0;
        b1 = 0f;
        b2 = -alpha * invA0;
        a1 = (-2f * cosW0) * invA0;
        a2 = (1f - alpha) * invA0;
    }

    public float Process(float input)
    {
        if (!float.IsFinite(input))
            input = 0f;
        float output = b0 * input + z1;
        z1 = b1 * input - a1 * output + z2;
        z2 = b2 * input - a2 * output;
        if (!float.IsFinite(output))
        {
            Reset();
            return 0f;
        }
        return output;
    }

    void SetBypass()
    {
        b0 = 1f;
        b1 = b2 = a1 = a2 = 0f;
    }

    static bool PrepareOmega(float freqHz, float q, int sampleRate, out float cosW0, out float alpha)
    {
        if (!float.IsFinite(freqHz) || !float.IsFinite(q) || sampleRate <= 0)
        {
            cosW0 = 1f;
            alpha = 0f;
            return false;
        }
        float clampedFreq = Math.Clamp(freqHz, 10f, sampleRate * 0.45f);
        float clampedQ = Math.Clamp(q, 0.1f, 20f);
        float w0 = (float)(AudioDsp.TwoPi * clampedFreq / sampleRate);
        cosW0 = MathF.Cos(w0);
        alpha = MathF.Sin(w0) / (2f * clampedQ);
        return true;
    }
}

/// <summary>
/// Pure, Godot-free DSP utilities: waveforms, envelopes, frequency glides, loop crossfading, soft limiting,
/// and 16-bit mono PCM conversion. Ours.
/// </summary>
public static class AudioDsp
{
    /// <summary>Default procedural audio sample rate (Hz): crisp up to ~11 kHz while fast to synthesize.</summary>
    public const int DefaultSampleRate = 22050;

    /// <summary>Minimum accepted sample rate when custom rates are passed to synthesisers.</summary>
    public const int MinSampleRate = 8000;

    /// <summary>Maximum accepted sample rate when custom rates are passed to synthesisers.</summary>
    public const int MaxSampleRate = 96000;

    internal const double TwoPi = Math.PI * 2.0;

    /// <summary>Evaluates <paramref name="waveform"/> at normalized phase <paramref name="phase01"/> in [0, 1).</summary>
    public static float EvaluateWaveform(Waveform waveform, float phase01, float pulseWidth = 0.5f)
    {
        if (!float.IsFinite(phase01))
            return 0f;
        float p = phase01 - MathF.Floor(phase01);
        return waveform switch
        {
            Waveform.Sine => MathF.Sin((float)(p * TwoPi)),
            Waveform.Triangle => p < 0.25f
                ? 4f * p
                : p < 0.75f
                    ? 2f - 4f * p
                    : -4f + 4f * p,
            Waveform.Sawtooth => 2f * p - 1f,
            Waveform.Square => p < Math.Clamp(pulseWidth, 0.05f, 0.95f) ? 1f : -1f,
            _ => 0f,
        };
    }

    /// <summary>Exponential pitch glide from <paramref name="startHz"/> to <paramref name="endHz"/> over normalized <paramref name="t01"/>.</summary>
    public static float GlideExp(float startHz, float endHz, float t01)
    {
        float t = Math.Clamp(t01, 0f, 1f);
        float s = MathF.Max(1f, startHz);
        float e = MathF.Max(1f, endHz);
        return s * MathF.Pow(e / s, t);
    }

    /// <summary>Linear pitch glide from <paramref name="startHz"/> to <paramref name="endHz"/> over normalized <paramref name="t01"/>.</summary>
    public static float GlideLinear(float startHz, float endHz, float t01)
    {
        float t = Math.Clamp(t01, 0f, 1f);
        return startHz + (endHz - startHz) * t;
    }

    /// <summary>
    /// Snaps <paramref name="desiredHz"/> to the nearest non-zero integer multiple of the loop fundamental
    /// (<paramref name="sampleRate"/> / <paramref name="loopSamples"/>) so periodic oscillators wrap seamlessly.
    /// </summary>
    public static float LoopFrequencyHz(float desiredHz, int loopSamples, int sampleRate)
    {
        if (loopSamples <= 0 || sampleRate <= 0 || !float.IsFinite(desiredHz) || desiredHz <= 0f)
            return 0f;
        double fundamental = sampleRate / (double)loopSamples;
        double cycles = Math.Max(1.0, Math.Round(desiredHz / fundamental));
        return (float)(cycles * fundamental);
    }

    /// <summary>Linear/curved ADSR envelope evaluated at <paramref name="timeSec"/>.</summary>
    public static float Adsr(
        float timeSec,
        float attackSec,
        float decaySec,
        float sustainLevel,
        float releaseStartSec,
        float releaseSec)
    {
        if (!float.IsFinite(timeSec) || timeSec < 0f)
            return 0f;

        float sustain = Math.Clamp(sustainLevel, 0f, 1f);
        float level;

        if (attackSec > 0f && timeSec < attackSec)
        {
            level = timeSec / attackSec;
        }
        else if (decaySec > 0f && timeSec < attackSec + decaySec)
        {
            float dt = (timeSec - attackSec) / decaySec;
            level = 1f + (sustain - 1f) * dt;
        }
        else
        {
            level = sustain;
        }

        if (timeSec >= releaseStartSec)
        {
            if (releaseSec <= 0f)
                return 0f;
            float rt = (timeSec - releaseStartSec) / releaseSec;
            if (rt >= 1f)
                return 0f;
            level *= 1f - rt;
        }

        return Math.Clamp(level, 0f, 1f);
    }

    /// <summary>Smooth attack followed by shaped power decay over [<paramref name="attackSec"/>, <paramref name="attackSec"/> + <paramref name="decaySec"/>].</summary>
    public static float AttackDecay(float timeSec, float attackSec, float decaySec, float curve = 2.0f)
    {
        if (!float.IsFinite(timeSec) || timeSec < 0f)
            return 0f;
        if (attackSec > 0f && timeSec < attackSec)
            return timeSec / attackSec;
        float dt = timeSec - MathF.Max(0f, attackSec);
        if (decaySec <= 0f || dt >= decaySec)
            return 0f;
        float rem = 1f - dt / decaySec;
        return MathF.Pow(Math.Clamp(rem, 0f, 1f), MathF.Max(0.25f, curve));
    }

    /// <summary>Pure exponential decay <c>exp(-timeSec / tauSec)</c>, returning 0 for negative times.</summary>
    public static float ExpDecay(float timeSec, float tauSec)
    {
        if (!float.IsFinite(timeSec) || timeSec < 0f || !float.IsFinite(tauSec) || tauSec <= 0f)
            return 0f;
        return MathF.Exp(-timeSec / tauSec);
    }

    /// <summary>Applies smooth raised-cosine fade-in and fade-out edges in place to prevent start/end clicks.</summary>
    public static void FadeEdges(Span<float> samples, int fadeInSamples, int fadeOutSamples)
    {
        int len = samples.Length;
        if (len == 0)
            return;

        int fi = Math.Clamp(fadeInSamples, 0, len);
        for (int i = 0; i < fi; i++)
        {
            float t = (i + 0.5f) / fi;
            float gain = 0.5f - 0.5f * MathF.Cos(MathF.PI * t);
            samples[i] *= gain;
        }

        int fo = Math.Clamp(fadeOutSamples, 0, len);
        for (int i = 0; i < fo; i++)
        {
            float t = (i + 0.5f) / fo;
            float gain = 0.5f + 0.5f * MathF.Cos(MathF.PI * t);
            samples[len - fo + i] *= gain;
        }
    }

    /// <summary>
    /// Folds the trailing <c>extended.Length - output.Length</c> samples onto the start of <paramref name="output"/>
    /// with an equal-power cosine/sine crossfade so looping clips repeat seamlessly without boundary clicks.
    /// </summary>
    public static void LoopCrossfade(ReadOnlySpan<float> extended, Span<float> output)
    {
        int n = output.Length;
        if (n == 0)
            return;
        if (extended.Length <= n)
        {
            extended[..Math.Min(extended.Length, n)].CopyTo(output);
            return;
        }

        int overlap = Math.Min(extended.Length - n, n / 2);
        extended[..n].CopyTo(output);

        for (int i = 0; i < overlap; i++)
        {
            float t = (i + 0.5f) / overlap;
            float fadeIn = MathF.Sin(t * (MathF.PI * 0.5f));
            float fadeOut = MathF.Cos(t * (MathF.PI * 0.5f));
            output[i] = extended[i] * fadeIn + extended[n + i] * fadeOut;
        }
    }

    /// <summary>
    /// Soft hyperbolic-tangent limiter keeping output strictly finite and within [-1, 1] without hard-clip flatlines.
    /// </summary>
    public static float SoftClip(float sample, float drive = 1.0f)
    {
        if (!float.IsFinite(sample))
            return 0f;
        float d = float.IsFinite(drive) && drive > 0.05f ? drive : 1.0f;
        return MathF.Tanh(sample * d);
    }

    /// <summary>Converts a single normalized float sample to a clamped 16-bit signed PCM sample in [-32767, 32767].</summary>
    public static short FloatToPcm16(float sample)
    {
        if (!float.IsFinite(sample))
            return 0;
        float clamped = Math.Clamp(sample, -1f, 1f);
        int scaled = (int)MathF.Round(clamped * short.MaxValue);
        return (short)Math.Clamp(scaled, -short.MaxValue, short.MaxValue);
    }

    /// <summary>
    /// Sanitizes, optionally removes DC offset, soft-limits, peak-caps, and converts float samples to 16-bit PCM.
    /// Guarantees every sample is finite, bounded within [-32767, 32767], and never hard-clips to flat rails.
    /// </summary>
    public static short[] FinalizeToPcm16(
        Span<float> buffer,
        float targetPeak = 0.90f,
        float softClipDrive = 1.15f,
        bool removeDc = true)
    {
        int len = buffer.Length;
        if (len == 0)
            return [];

        float peakLimit = float.IsFinite(targetPeak) ? Math.Clamp(targetPeak, 0.05f, 0.98f) : 0.90f;

        // Sanitize non-finite values and measure DC mean.
        double sum = 0.0;
        for (int i = 0; i < len; i++)
        {
            float s = buffer[i];
            if (!float.IsFinite(s))
                s = 0f;
            buffer[i] = s;
            sum += s;
        }

        if (removeDc)
        {
            float mean = (float)(sum / len);
            for (int i = 0; i < len; i++)
                buffer[i] -= mean;
        }

        // Soft-clip pass and peak measurement.
        float maxAbs = 0f;
        for (int i = 0; i < len; i++)
        {
            float limited = SoftClip(buffer[i], softClipDrive);
            buffer[i] = limited;
            float abs = MathF.Abs(limited);
            if (abs > maxAbs)
                maxAbs = abs;
        }

        // Scale down if above peakLimit (or normalize quiet signals only if caller explicitly wants scaling?
        // Preserve dynamic intent of cue gain, only bringing over-ceiling signals cleanly inside peakLimit).
        float scale = maxAbs > peakLimit ? peakLimit / maxAbs : 1f;
        var pcm = new short[len];
        for (int i = 0; i < len; i++)
            pcm[i] = FloatToPcm16(buffer[i] * scale);

        return pcm;
    }

    /// <summary>
    /// Serializes 16-bit mono PCM samples into little-endian bytes (exact layout for 16-bit PCM WAV streams).
    /// </summary>
    public static byte[] ToPcm16Bytes(ReadOnlySpan<short> samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            short s = samples[i];
            bytes[i * 2] = (byte)(s & 0xFF);
            bytes[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        return bytes;
    }

    /// <summary>Validates and clamps a requested sample rate into [<see cref="MinSampleRate"/>, <see cref="MaxSampleRate"/>].</summary>
    public static int ValidateSampleRate(int sampleRate) =>
        Math.Clamp(sampleRate <= 0 ? DefaultSampleRate : sampleRate, MinSampleRate, MaxSampleRate);
}
