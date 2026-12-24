using System.Globalization;

namespace RadioLibrary;

/// <summary>The arithmetic of the displays, without WPF.</summary>
internal static class SpectrumMath
{
    /// <summary>Levels are kept inside ±this, so that averages survive the -infinity of an empty bin.</summary>
    public const float LevelLimit = 300f;

    /// <summary>The frequency at which bin 0 starts.</summary>
    public static double FirstBinStart(double center, double span, int bins, BinAlignment alignment) =>
        alignment == BinAlignment.Edge ? center - span / 2 : center - (bins / 2 + 0.5) * (span / bins);

    /// <summary>One value per column of the view; -infinity where there is no data.</summary>
    /// <param name="fillTop">An FFT ends half a bin below the top of its span: the last bin fills that gap.</param>
    public static void Project(ReadOnlySpan<float> bins, double start, double binHz,
        double viewStart, double viewSpan, Span<float> columns, Detector detector, bool interpolate, bool fillTop = false)
    {
        int n = bins.Length;
        double first = (viewStart - start) / binHz, step = viewSpan / binHz / columns.Length;
        bool lerp = interpolate && step < 1;
        for (int x = 0; x < columns.Length; x++)
        {
            double b0 = first + x * step, b1 = first + (x + 1) * step;
            int i0 = (int)Math.Floor(b0);
            if (fillTop && i0 == n && b0 < n + 0.5) i0 = n - 1;
            int i1 = Math.Max(i0 + 1, (int)Math.Ceiling(b1 - 1e-9));
            if (n == 0 || i1 <= 0 || i0 >= n) { columns[x] = float.NegativeInfinity; continue; }

            if (lerp)
            {
                double c = (b0 + b1) / 2 - 0.5;
                int k = (int)Math.Floor(c);
                float a = bins[Math.Clamp(k, 0, n - 1)], b = bins[Math.Clamp(k + 1, 0, n - 1)];
                columns[x] = a + (b - a) * (float)(c - k);
                continue;
            }
            columns[x] = Reduce(bins[Math.Max(0, i0)..Math.Min(n, i1)], detector);
        }
    }

    public static float Reduce(ReadOnlySpan<float> values, Detector detector)
    {
        if (detector == Detector.Sample) return values[values.Length / 2];
        float r = values[0];
        if (detector == Detector.Peak)
        {
            // By far the most used, and run for every pixel of a waterfall.
            foreach (float v in values) if (v > r) r = v;
            return r;
        }
        for (int i = 1; i < values.Length; i++)
        {
            float v = values[i];
            r = detector == Detector.Minimum ? Math.Min(v, r) : r + v;
        }
        return detector == Detector.Average ? r / values.Length : r;
    }

    /// <summary>The level of the noise: a quarter of the bins are below it. NaN without bins.</summary>
    public static float NoiseFloor(ReadOnlySpan<float> bins)
    {
        if (bins.IsEmpty) return float.NaN;
        int count = Math.Min(bins.Length, 1024);
        Span<float> some = stackalloc float[count];
        for (int i = 0; i < count; i++) some[i] = bins[(int)((long)i * bins.Length / count)];
        some.Sort();
        return some[(int)(count * 0.25)];
    }

    /// <summary>The next 1, 2 or 5 times a power of ten.</summary>
    public static double NiceStep(double atLeast)
    {
        if (!(atLeast > 0) || double.IsInfinity(atLeast)) return 1;
        double p = Math.Pow(10, Math.Floor(Math.Log10(atLeast)));
        double m = atLeast / p;
        return (m <= 1.0000001 ? 1 : m <= 2.0000001 ? 2 : m <= 5.0000001 ? 5 : 10) * p;
    }

    private static readonly double[] TimeSteps = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 21600, 43200, 86400];

    /// <summary>In seconds.</summary>
    public static double NiceTimeStep(double atLeast) =>
        atLeast < 1 ? NiceStep(atLeast) : Array.Find(TimeSteps, s => s >= atLeast) is var s && s > 0 ? s : 86400;

    public static FrequencyUnit UnitFor(double hz) => Math.Abs(hz) switch
    {
        >= 1e9 => FrequencyUnit.GHz,
        >= 1e6 => FrequencyUnit.MHz,
        >= 1e3 => FrequencyUnit.KHz,
        _ => FrequencyUnit.Hz,
    };

    public static double Scale(FrequencyUnit unit) => unit switch
    {
        FrequencyUnit.GHz => 1e9, FrequencyUnit.MHz => 1e6, FrequencyUnit.KHz => 1e3, _ => 1,
    };

    public static string Name(FrequencyUnit unit) => unit == FrequencyUnit.KHz ? "kHz" : unit.ToString();

    /// <summary>With as many decimals as a step of <paramref name="resolution"/> Hz needs.</summary>
    public static string Format(double hz, double resolution, FrequencyUnit unit)
    {
        double scale = Scale(unit);
        int decimals = Math.Clamp((int)Math.Ceiling(-Math.Log10(resolution / scale) - 1e-9), 0, 9);
        string text = (hz / scale).ToString("F" + decimals, CultureInfo.InvariantCulture);
        return text.StartsWith('-') && text.All(c => c is '-' or '0' or '.') ? text[1..] : text;
    }
}
