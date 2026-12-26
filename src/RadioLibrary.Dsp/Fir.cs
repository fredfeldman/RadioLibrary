using System.Numerics;
using System.Runtime.InteropServices;

namespace RadioLibrary.Dsp;

/// <summary>Designs of finite filters, with a Kaiser window.</summary>
internal static class FirDesign
{
    /// <summary>A low-pass, down by half at <paramref name="cutoff"/> and by <paramref name="attenuation"/> dB half a transition later.</summary>
    public static float[] LowPass(double cutoff, double transition, double rate, double attenuation = 80)
    {
        double beta = attenuation > 50 ? 0.1102 * (attenuation - 8.7) : 0.5842 * Math.Pow(attenuation - 21, 0.4) + 0.07886 * (attenuation - 21);
        int half = Half(transition, rate, attenuation);
        var taps = new double[2 * half + 1];
        for (int i = -half; i <= half; i++)
        {
            double x = 2 * cutoff / rate * i, t = (double)i / half;
            taps[i + half] = (i == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x)) * Bessel(beta * Math.Sqrt(1 - t * t));
        }
        double sum = taps.Sum();
        return [.. taps.Select(v => (float)(v / sum))];
    }

    /// <summary>How many samples such a filter has on either side of its middle.</summary>
    public static int Half(double transition, double rate, double attenuation) =>
        Math.Max(2, (int)Math.Ceiling((attenuation - 7.95) / (2.285 * 2 * Math.PI * transition / rate) / 2));

    /// <summary>The modified Bessel function of order zero.</summary>
    public static double Bessel(double x)
    {
        double sum = 1, term = 1;
        for (int k = 1; term > sum * 1e-12; k++)
        {
            term *= x / 2 / k * (x / 2 / k);
            sum += term;
        }
        return sum;
    }
}

/// <summary>One real filter over a stream in blocks of any size, that keeps one in <c>decimation</c> outputs.</summary>
internal sealed class Fir(float[] taps, int decimation = 1)
{
    // The order in which the samples lie.
    private readonly float[] _taps = [.. Enumerable.Reverse(taps)];
    private float[] _samples = new float[taps.Length + 4096];
    private int _count = taps.Length - 1, _skip;

    public int MaxOutput(int input) => input / decimation + 1;

    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        if (_count + input.Length > _samples.Length) Array.Resize(ref _samples, 2 * (_count + input.Length));
        input.CopyTo(_samples.AsSpan(_count));
        _count += input.Length;
        int at = _skip, written = 0;
        for (; at + _taps.Length <= _count; at += decimation) output[written++] = Dot(_samples.AsSpan(at, _taps.Length), _taps);
        int keep = Math.Min(at, _count);
        _samples.AsSpan(keep, _count - keep).CopyTo(_samples);
        (_count, _skip) = (_count - keep, at - keep);
        return written;
    }

    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var va = MemoryMarshal.Cast<float, Vector<float>>(a);
        var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
        var sum = Vector<float>.Zero;
        for (int i = 0; i < va.Length && i < vb.Length; i++) sum += va[i] * vb[i];
        float rest = Vector.Sum(sum);
        for (int i = va.Length * Vector<float>.Count; i < a.Length; i++) rest += a[i] * b[i];
        return rest;
    }
}

/// <summary>Turns real samples of one rate into those of any other.</summary>
internal sealed class Resampler
{
    private const int Phases = 512;

    private readonly double _step;
    private readonly int _length;
    private readonly float[] _taps;         // Phases + 1 sets of _length
    private float[] _samples;
    private int _count;
    private double _at;

    /// <param name="cutoff">In Hz, where the sound ends.</param>
    /// <param name="stop">In Hz, from where nothing may pass.</param>
    public Resampler(double inputRate, double outputRate, double cutoff, double stop)
    {
        _step = inputRate / outputRate;
        // One long low-pass at a rate as many times higher as there are phases, of which each output takes one in so many.
        var taps = FirDesign.LowPass((cutoff + stop) / 2, stop - cutoff, inputRate * Phases, 70);
        _length = taps.Length / Phases + 2;
        _taps = new float[(Phases + 1) * _length];
        for (int p = 0; p <= Phases; p++)
        {
            for (int i = 0; i < _length; i++)
            {
                // The filter turned around, at a distance of p / Phases of a sample.
                int k = taps.Length - 1 - ((i + 1) * Phases - p);
                _taps[p * _length + i] = k >= 0 && k < taps.Length ? taps[k] * Phases : 0;
            }
        }
        _samples = new float[_length + 4096];
        _count = _length - 1;
    }

    public int MaxOutput(int input) => (int)(input / _step) + 2;

    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        if (_count + input.Length > _samples.Length) Array.Resize(ref _samples, 2 * (_count + input.Length));
        input.CopyTo(_samples.AsSpan(_count));
        _count += input.Length;
        int written = 0;
        for (; (int)_at + _length <= _count; _at += _step)
        {
            int whole = (int)_at;
            double phase = (_at - whole) * Phases;
            int p = (int)phase;
            float f = (float)(phase - p);
            var from = _samples.AsSpan(whole, _length);
            float a = Fir.Dot(from, _taps.AsSpan(p * _length, _length)), b = Fir.Dot(from, _taps.AsSpan((p + 1) * _length, _length));
            output[written++] = a + (b - a) * f;
        }
        int keep = Math.Min((int)_at, _count);
        _samples.AsSpan(keep, _count - keep).CopyTo(_samples);
        _count -= keep;
        _at -= keep;
        return written;
    }
}
