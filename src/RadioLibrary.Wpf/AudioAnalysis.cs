using System.Numerics;
using RadioLibrary.Dsp;

namespace RadioLibrary;

/// <summary>The FFT, bands and weighting of <see cref="AudioSpectrum"/>, without WPF.</summary>
internal sealed class AudioAnalysis
{
    private readonly Fft _fft;
    private readonly double[] _window;
    private readonly Complex[] _work;
    private readonly double _scale;

    public AudioAnalysis(int size, FftWindow window)
    {
        Size = size;
        _fft = new(size);
        _window = Fft.Window(window, size);
        double sum = _window.Sum();
        _scale = 2 / sum;
        NoiseBandwidth = size * _window.Sum(w => w * w) / (sum * sum);
        _work = new Complex[size];
        Power = new double[size / 2 + 1];
    }

    public int Size { get; }
    /// <summary>In bins, the width of the noise that one bin takes in.</summary>
    public double NoiseBandwidth { get; }
    /// <summary>Per bin, from 0 Hz to half the sample rate. A sine of amplitude 1 on a bin gives 1.</summary>
    public double[] Power { get; }

    /// <summary>Fills <see cref="Power"/> from a ring of samples that starts at <paramref name="oldest"/>.</summary>
    public void Run(float[] ring, int oldest)
    {
        int n = Size;
        for (int i = 0; i < n; i++) _work[i] = ring[(oldest + i) % n] * _window[i];
        _fft.Transform(_work);
        for (int i = 0; i <= n / 2; i++)
        {
            // 0 Hz and half the sample rate have no mirror image to add.
            double amplitude = _work[i].Magnitude * _scale * (i == 0 || i == n / 2 ? 0.5 : 1);
            Power[i] = amplitude * amplitude;
        }
    }

    /// <summary>In dB, by IEC 61672-1: 0 at 1 kHz.</summary>
    public static double Weight(AudioWeighting weighting, double hz)
    {
        double f = hz * hz, low = 20.598997 * 20.598997, high = 12194.217 * 12194.217;
        double c = high * f / ((f + low) * (f + high));
        return weighting switch
        {
            AudioWeighting.A => 20 * Math.Log10(Math.Max(c * f / Math.Sqrt((f + 107.65265 * 107.65265) * (f + 737.86223 * 737.86223)), 1e-15)) + 2.0,
            AudioWeighting.C => 20 * Math.Log10(Math.Max(c, 1e-15)) + 0.062,
            _ => 0,
        };
    }

    /// <summary>The bands whose middle lies in the range, as their edges. Octaves count from 1 kHz.</summary>
    public static (double Low, double High)[] Bands(AudioBands bands, int count, FrequencyScale scale, double low, double high)
    {
        int parts = bands switch { AudioBands.Octave => 1, AudioBands.ThirdOctave => 3, AudioBands.SixthOctave => 6, AudioBands.TwelfthOctave => 12, _ => 0 };
        if (parts == 0)
        {
            double Edge(int i) => scale == FrequencyScale.Linear ? low + (high - low) * i / count : low * Math.Pow(high / low, (double)i / count);
            return [.. Enumerable.Range(0, count).Select(i => (Edge(i), Edge(i + 1)))];
        }
        double Middle(int k) => 1000 * Math.Pow(2, (double)k / parts);
        // The nominal 20 Hz band lies at 19.7 Hz, and the user asks for it by its name.
        int first = (int)Math.Ceiling(Math.Log2(low / 1000 / 1.02) * parts), last = (int)Math.Floor(Math.Log2(high / 1000 * 1.02) * parts);
        double side = Math.Pow(2, 0.5 / parts);
        return last < first ? [(low, high)] : [.. Enumerable.Range(first, last - first + 1).Select(k => (Middle(k) / side, Middle(k) * side))];
    }

    /// <summary>The power of a band, from powers per bin.</summary>
    public double InBand(ReadOnlySpan<double> power, double binHz, double low, double high, BandLevel level)
    {
        double from = low / binHz + 0.5, to = high / binHz + 0.5;       // bin i lies from i to i + 1
        if (from >= power.Length) return 0;
        to = Math.Min(to, power.Length);
        if (to - from < 1)
        {
            // Narrower than a bin: what the FFT has at its middle, as it knows no better.
            double at = (from + to) / 2 - 0.5;
            int i = Math.Clamp((int)at, 0, power.Length - 2);
            return power[i] + (power[i + 1] - power[i]) * Math.Clamp(at - i, 0, 1);
        }
        double sum = 0, most = 0;
        for (int i = (int)from; i < to; i++)
        {
            sum += power[i] * (Math.Min(i + 1, to) - Math.Max(i, from));
            most = Math.Max(most, power[i]);
        }
        return level == BandLevel.Peak ? most : sum / NoiseBandwidth;
    }
}
