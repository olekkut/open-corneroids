// Ours: unit tests for Godot-free procedural audio DSP primitives and PCM16 conversion.

using OpenCorneroids.Simulation.Audio;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.Audio;

public sealed class AudioDspTests
{
    [Fact]
    public void SynthRng_SameSeed_ProducesIdenticalSequence()
    {
        var a = new SynthRng(12345u);
        var b = new SynthRng(12345u);

        for (int i = 0; i < 256; i++)
            Assert.Equal(a.NextUInt(), b.NextUInt());
    }

    [Fact]
    public void SynthRng_ZeroSeed_ProducesNonDegenerateBoundedValues()
    {
        var rng = new SynthRng(0u);
        float min = float.MaxValue;
        float max = float.MinValue;
        int distinct = 0;
        uint prev = rng.NextUInt();

        for (int i = 0; i < 512; i++)
        {
            float s = rng.NextSigned();
            Assert.True(float.IsFinite(s));
            Assert.InRange(s, -1f, 1f);
            if (s < min) min = s;
            if (s > max) max = s;

            uint next = rng.NextUInt();
            if (next != prev) distinct++;
            prev = next;
        }

        Assert.True(distinct > 400);
        Assert.True(min < -0.7f && max > 0.7f);
    }

    [Fact]
    public void NoiseGenerators_AreDeterministicBoundedAndSpectrallyOrdered()
    {
        var whiteRng = new SynthRng(77u);
        var pinkA = new PinkNoiseGenerator(77u);
        var pinkB = new PinkNoiseGenerator(77u);
        var brownA = new BrownNoiseGenerator(77u);
        var brownB = new BrownNoiseGenerator(77u);

        double whiteDiffSum = 0;
        double brownDiffSum = 0;
        float prevWhite = 0f;
        float prevBrown = 0f;

        for (int i = 0; i < 2048; i++)
        {
            float w = whiteRng.NextWhiteNoise();
            float p1 = pinkA.Next();
            float p2 = pinkB.Next();
            float b1 = brownA.Next();
            float b2 = brownB.Next();

            Assert.Equal(p1, p2);
            Assert.Equal(b1, b2);
            Assert.InRange(p1, -1f, 1f);
            Assert.InRange(b1, -1f, 1f);

            if (i > 0)
            {
                whiteDiffSum += Math.Abs(w - prevWhite);
                brownDiffSum += Math.Abs(b1 - prevBrown);
            }
            prevWhite = w;
            prevBrown = b1;
        }

        // Brown noise integrates white noise and therefore varies much more smoothly sample-to-sample.
        Assert.True(brownDiffSum < whiteDiffSum * 0.4);
    }

    [Theory]
    [InlineData(Waveform.Sine)]
    [InlineData(Waveform.Triangle)]
    [InlineData(Waveform.Sawtooth)]
    [InlineData(Waveform.Square)]
    public void PhaseOscillator_AllWaveforms_StayWithinUnitBoundsAndGlideSmoothly(Waveform waveform)
    {
        var osc = new PhaseOscillator();
        const int sr = AudioDsp.DefaultSampleRate;
        float min = float.MaxValue;
        float max = float.MinValue;

        for (int i = 0; i < 2000; i++)
        {
            float hz = AudioDsp.GlideExp(800f, 120f, i / 2000f);
            float sample = osc.Next(waveform, hz, sr);
            Assert.True(float.IsFinite(sample));
            Assert.InRange(sample, -1f, 1f);
            if (sample < min) min = sample;
            if (sample > max) max = sample;
        }

        Assert.True(min < -0.9f && max > 0.9f);
    }

    [Fact]
    public void PhaseOscillator_FrequencySweepSine_HasNoPhaseDiscontinuityClicks()
    {
        var osc = new PhaseOscillator();
        const int sr = AudioDsp.DefaultSampleRate;
        float prev = osc.NextSine(1200f, sr);
        float maxDelta = 0f;

        for (int i = 1; i < 1500; i++)
        {
            float hz = AudioDsp.GlideExp(1200f, 120f, i / 1500f);
            float cur = osc.NextSine(hz, sr);
            float delta = MathF.Abs(cur - prev);
            if (delta > maxDelta) maxDelta = delta;
            prev = cur;
        }

        // Max analytical step of a 1200 Hz sine at 22050 Hz is 2*pi*1200/22050 ~= 0.342.
        Assert.True(maxDelta < 0.38f, $"Expected smooth swept sine, got max step {maxDelta}");
    }

    [Fact]
    public void Filters_AttenuateStopBandsAndSanitizeNonFiniteInputs()
    {
        const int sr = AudioDsp.DefaultSampleRate;
        var lp = BiquadFilter.LowPass(300f, 0.707f, sr);
        var hp = BiquadFilter.HighPass(2000f, 0.707f, sr);
        var bp = BiquadFilter.BandPass(1000f, 2.0f, sr);

        float lpLow = MeasureSineRms(120f, sr, x => lp.Process(x));
        lp.Reset();
        float lpHigh = MeasureSineRms(4000f, sr, x => lp.Process(x));
        Assert.True(lpLow > lpHigh * 5f, $"LowPass should pass 120 Hz ({lpLow}) over 4000 Hz ({lpHigh})");

        float hpLow = MeasureSineRms(120f, sr, x => hp.Process(x));
        hp.Reset();
        float hpHigh = MeasureSineRms(4500f, sr, x => hp.Process(x));
        Assert.True(hpHigh > hpLow * 5f, $"HighPass should pass 4500 Hz ({hpHigh}) over 120 Hz ({hpLow})");

        float bpCenter = MeasureSineRms(1000f, sr, x => bp.Process(x));
        bp.Reset();
        float bpOff = MeasureSineRms(150f, sr, x => bp.Process(x));
        Assert.True(bpCenter > bpOff * 3f, $"BandPass should peak at 1000 Hz ({bpCenter}) over 150 Hz ({bpOff})");

        // Non-finite samples must never poison filter state into NaN.
        Assert.True(float.IsFinite(lp.Process(float.NaN)));
        Assert.True(float.IsFinite(lp.Process(float.PositiveInfinity)));
        Assert.True(float.IsFinite(lp.Process(0.5f)));

        var opLp = new OnePoleLowPass(400f, sr);
        var opHp = new OnePoleHighPass(400f, sr);
        Assert.True(float.IsFinite(opLp.Process(float.NaN)));
        Assert.True(float.IsFinite(opHp.Process(float.NegativeInfinity)));
    }

    [Fact]
    public void LoopFrequencyHz_SnapsToExactIntegerCycles()
    {
        const int sr = AudioDsp.DefaultSampleRate;
        const int loopSamples = 13230; // 0.6 s at 22050 Hz
        float snapped = AudioDsp.LoopFrequencyHz(110f, loopSamples, sr);

        double exactCycles = snapped * loopSamples / sr;
        Assert.True(Math.Abs(exactCycles - Math.Round(exactCycles)) < 1e-4,
            $"Expected integer cycles, got {exactCycles}");
    }

    [Fact]
    public void EnvelopesAndEdgeFades_StayBoundedAndTaperEndpoints()
    {
        Assert.Equal(0f, AudioDsp.Adsr(-0.1f, 0.05f, 0.1f, 0.6f, 0.3f, 0.1f));
        Assert.Equal(1f, AudioDsp.Adsr(0.05f, 0.05f, 0.1f, 0.6f, 0.3f, 0.1f), 3);
        Assert.Equal(0.6f, AudioDsp.Adsr(0.20f, 0.05f, 0.1f, 0.6f, 0.3f, 0.1f), 3);
        Assert.Equal(0f, AudioDsp.Adsr(0.45f, 0.05f, 0.1f, 0.6f, 0.3f, 0.1f));

        var buf = new float[200];
        Array.Fill(buf, 1f);
        AudioDsp.FadeEdges(buf, fadeInSamples: 20, fadeOutSamples: 20);
        Assert.True(buf[0] < 0.05f);
        Assert.Equal(1f, buf[100], 5);
        Assert.True(buf[^1] < 0.05f);
    }

    [Fact]
    public void FinalizeToPcm16_SanitizesNonFinitePreventsHardClippingAndSerializesLittleEndian()
    {
        var hot = new float[256];
        for (int i = 0; i < hot.Length; i++)
            hot[i] = MathF.Sin(i * 0.25f) * 8.0f;
        hot[10] = float.NaN;
        hot[20] = float.PositiveInfinity;
        hot[30] = float.NegativeInfinity;

        short[] pcm = AudioDsp.FinalizeToPcm16(hot, targetPeak: 0.90f, softClipDrive: 1.2f, removeDc: true);
        Assert.Equal(hot.Length, pcm.Length);

        int peak = 0;
        for (int i = 0; i < pcm.Length; i++)
        {
            Assert.InRange(pcm[i], (short)-short.MaxValue, short.MaxValue);
            int abs = Math.Abs(pcm[i]);
            if (abs > peak) peak = abs;
        }
        Assert.True(peak > 0 && peak <= (int)(short.MaxValue * 0.91f));

        // Verify exact little-endian PCM16 byte layout.
        short[] known = [0, 1, -1, 0x1234, -32767, 32767];
        byte[] bytes = AudioDsp.ToPcm16Bytes(known);
        Assert.Equal(known.Length * 2, bytes.Length);
        Assert.Equal(0x00, bytes[0]);
        Assert.Equal(0x00, bytes[1]);
        Assert.Equal(0x01, bytes[2]);
        Assert.Equal(0x00, bytes[3]);
        Assert.Equal(0xFF, bytes[4]);
        Assert.Equal(0xFF, bytes[5]);
        Assert.Equal(0x34, bytes[6]);
        Assert.Equal(0x12, bytes[7]);
    }

    [Fact]
    public void SoftClip_AlwaysBoundedInsideUnitInterval()
    {
        Assert.Equal(0f, AudioDsp.SoftClip(float.NaN));
        Assert.Equal(0f, AudioDsp.SoftClip(float.PositiveInfinity));
        Assert.InRange(AudioDsp.SoftClip(100f, 1.5f), -1f, 1f);
        Assert.InRange(AudioDsp.SoftClip(-100f, 1.5f), -1f, 1f);
        Assert.True(AudioDsp.SoftClip(100f, 1.5f) > 0.99f);
        Assert.True(AudioDsp.SoftClip(-100f, 1.5f) < -0.99f);
    }

    static float MeasureSineRms(float freqHz, int sr, Func<float, float> process)
    {
        var osc = new PhaseOscillator();
        double sumSq = 0;
        const int warmup = 256;
        const int measure = 1024;
        for (int i = 0; i < warmup + measure; i++)
        {
            float y = process(osc.NextSine(freqHz, sr));
            if (i >= warmup)
                sumSq += y * y;
        }
        return (float)Math.Sqrt(sumSq / measure);
    }
}
