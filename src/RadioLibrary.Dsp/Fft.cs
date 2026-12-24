using System.Numerics;

namespace RadioLibrary.Dsp;

/// <summary>The window of an FFT: how sharply it tells tones apart, against how well it hides strong ones beside weak ones.</summary>
public enum FftWindow
{
    /// <summary>None. For signals that repeat exactly within the FFT.</summary>
    Rectangular,
    /// <summary>Good for most uses.</summary>
    Hann,
    Hamming,
    /// <summary>Shows weak tones beside strong ones.</summary>
    BlackmanHarris,
    /// <summary>Shows the level of a tone exactly, and its frequency broadly.</summary>
    FlatTop,
}

/// <summary>A fast Fourier transform of one size.</summary>
public sealed class Fft
{
    private readonly Complex[] _twiddles;
    private readonly int[] _reversed;

    /// <param name="size">A power of two.</param>
    public Fft(int size)
    {
        if (size < 2 || !BitOperations.IsPow2(size)) throw new ArgumentOutOfRangeException(nameof(size), size, "The size of an FFT must be a power of two.");
        Size = size;
        _twiddles = [.. Enumerable.Range(0, size / 2).Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / size))];
        _reversed = new int[size];
        for (int i = 1; i < size; i++) _reversed[i] = _reversed[i >> 1] >> 1 | ((i & 1) != 0 ? size >> 1 : 0);
    }

    public int Size { get; }

    /// <summary>Transforms in place. Bin 0 is 0 Hz, and the upper half has the negative frequencies.</summary>
    public void Transform(Span<Complex> data)
    {
        int n = Size;
        if (data.Length != n) throw new ArgumentException($"This FFT takes {n} samples, not {data.Length}.", nameof(data));
        for (int i = 0; i < n; i++)
        {
            int r = _reversed[i];
            if (r > i) (data[i], data[r]) = (data[r], data[i]);
        }
        for (int half = 1; half < n; half *= 2)
        {
            int stride = n / (2 * half);
            for (int block = 0; block < n; block += 2 * half)
            {
                for (int k = 0; k < half; k++)
                {
                    var a = data[block + k];
                    var b = data[block + k + half] * _twiddles[k * stride];
                    data[block + k] = a + b;
                    data[block + k + half] = a - b;
                }
            }
        }
    }

    /// <summary>A window as one factor per sample.</summary>
    public static double[] Window(FftWindow window, int size)
    {
        double[] a = window switch
        {
            FftWindow.Rectangular => [1],
            FftWindow.Hamming => [0.54, 0.46],
            FftWindow.BlackmanHarris => [0.35875, 0.48829, 0.14128, 0.01168],
            FftWindow.FlatTop => [0.21557895, 0.41663158, 0.277263158, 0.083578947, 0.006947368],
            _ => [0.5, 0.5],
        };
        var w = new double[size];
        for (int i = 0; i < size; i++)
            for (int k = 0; k < a.Length; k++) w[i] += (k % 2 == 0 ? 1 : -1) * a[k] * Math.Cos(2 * Math.PI * k * i / size);
        return w;
    }
}

/// <summary>Spectra of IQ samples, ready for a spectrum or waterfall display.</summary>
/// <param name="size">In samples, a power of two. As many levels come out.</param>
public sealed class IqSpectrum(int size, FftWindow window = FftWindow.BlackmanHarris)
{
    private readonly Fft _fft = new(size);
    private readonly double[] _window = Fft.Window(window, size);
    private readonly double _scale = 1 / Fft.Window(window, size).Sum();
    private readonly Complex[] _work = new Complex[size];

    public int Size => size;

    /// <summary>One spectrum in dB, lowest frequency first. A carrier of amplitude 1 on a bin is 0 dB.</summary>
    /// <param name="iq">I and Q in turn, at least <see cref="Size"/> pairs. The first ones are used.</param>
    /// <param name="levels">Takes <see cref="Size"/> levels.</param>
    public void Compute(ReadOnlySpan<float> iq, Span<float> levels)
    {
        for (int i = 0; i < size; i++) _work[i] = new Complex(iq[2 * i], iq[2 * i + 1]) * _window[i];
        _fft.Transform(_work);
        for (int i = 0; i < size; i++)
        {
            var bin = _work[(i + size / 2) % size] * _scale;
            levels[i] = (float)(10 * Math.Log10(bin.Real * bin.Real + bin.Imaginary * bin.Imaginary + 1e-30));
        }
    }
}
