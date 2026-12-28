namespace RadioLibrary;

/// <summary>
/// Finds how uneven the noise of a spectrum is, such as from the filters of a receiver, so that a display can draw it level.
/// Signals up to about an eighth of the span are left out of it.
/// </summary>
internal sealed class NoiseShape
{
    /// <summary>With less there is too little noise to tell from signals.</summary>
    private const int MinBins = 64;
    /// <summary>In dB, how far the noise may be from its usual level. Beyond that there is nothing to receive.</summary>
    private const float MaxShift = 40;
    /// <summary>In seconds, how fast it follows.</summary>
    private const double Settling = 1;

    // The noise in blocks of bins, steadied over time, and its shape: how far it is above its usual level.
    private float[] _noise = [], _shape = [];
    private int _bins, _count;

    public void Reset() => (_noise, _shape, _bins, _count) = ([], [], 0, 0);

    /// <param name="seconds">Since the last one.</param>
    public void Add(ReadOnlySpan<float> levels, double seconds)
    {
        if (levels.Length < MinBins) { Reset(); return; }
        int blocks = Math.Clamp(levels.Length / 8, 8, 96);
        if (_bins != levels.Length) (_noise, _shape, _bins, _count) = (new float[blocks], new float[blocks], levels.Length, 0);

        // The mean of the first ones, so that it is steady soon.
        float weight = (float)Math.Max(1.0 / ++_count, 1 - Math.Exp(-seconds / Settling));
        if (_count > 1000) _count = 1000;
        for (int b = 0; b < blocks; b++)
        {
            float noise = SpectrumMath.NoiseFloor(levels[(int)((long)b * _bins / blocks)..(int)((long)(b + 1) * _bins / blocks)]);
            _noise[b] += (noise - _noise[b]) * weight;
        }
        FindShape();
    }

    /// <summary>In dB, how far the noise at a place is above its usual level. 0 if not known.</summary>
    /// <param name="bin">Bin 0 goes from 0 to 1.</param>
    public float At(double bin) => _bins == 0 ? 0 : At(_shape, bin / _bins);

    /// <summary>What is known now, to keep for <see cref="At(float[], double)"/>. Empty if nothing.</summary>
    public float[] Shape => [.. _shape];

    /// <summary>In dB, how far the noise is above its usual level.</summary>
    /// <param name="part">The place in the span, from 0 to 1.</param>
    public static float At(float[] shape, double part)
    {
        if (shape.Length == 0) return 0;
        double at = Math.Clamp(part * shape.Length - 0.5, 0, shape.Length - 1);
        int i = Math.Min((int)at, shape.Length - 2);
        return shape[i] + (shape[i + 1] - shape[i]) * (float)(at - i);
    }

    private void FindShape()
    {
        int n = _noise.Length, width = n / 8 + 1;
        float usual = Quantile(_noise, 0.5), lowest = usual - MaxShift;
        var noise = Array.ConvertAll(_noise, v => Math.Max(v, lowest));

        // Without narrow peaks, but this also cuts off noise that rises to an end of the span.
        // So the large bend is found from the rest, and what remains is nearly even there.
        var under = WithoutPeaks(noise, width);
        var bend = new double[n];
        for (int round = 0; round < 3; round++)
        {
            if (!Bend(noise, under, bend)) break;
            var rest = new float[n];
            for (int i = 0; i < n; i++) rest[i] = noise[i] - (float)bend[i];
            rest = WithoutPeaks(rest, width);
            // Neither goes above the noise, so the higher one is nearer. A steep filter is no parabola.
            for (int i = 0; i < n; i++) under[i] = Math.Max(under[i], rest[i] + (float)bend[i]);
        }

        for (int i = 0; i < n; i++) _shape[i] = (under[Math.Max(0, i - 1)] + under[i] + under[Math.Min(n - 1, i + 1)]) / 3;
        // The same part of it is below as with the noise floor, so that the noise comes to lie at that.
        float level = Quantile(_shape, 0.25);
        for (int i = 0; i < n; i++) _shape[i] = Math.Clamp(_shape[i] - level, -MaxShift, MaxShift);
    }

    private static float Quantile(float[] values, double part)
    {
        var sorted = (float[])values.Clone();
        Array.Sort(sorted);
        return sorted[(int)(sorted.Length * part)];
    }

    /// <summary>Takes away what rises and falls again within <paramref name="width"/>. Dips stay.</summary>
    private static float[] WithoutPeaks(float[] values, int width)
    {
        int n = values.Length;
        var lows = new float[n - width + 1];
        for (int i = 0; i < lows.Length; i++) lows[i] = SpectrumMath.Reduce(values.AsSpan(i, width), Detector.Minimum);
        var result = new float[n];
        for (int i = 0; i < n; i++)
        {
            result[i] = float.NegativeInfinity;
            for (int k = Math.Max(0, i - width + 1); k <= Math.Min(i, lows.Length - 1); k++) result[i] = Math.Max(result[i], lows[k]);
        }
        return result;
    }

    /// <summary>The parabola nearest to the noise, without the blocks that stand out from what was found so far. False with too few.</summary>
    private static bool Bend(float[] noise, float[] under, double[] bend)
    {
        int n = noise.Length, used = 0;
        double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        double X(int i) => 2.0 * i / (n - 1) - 1;
        for (int i = 0; i < n; i++)
        {
            if (noise[i] - under[i] > 3) continue;
            double x = X(i), y = noise[i];
            used++;
            s0++; s1 += x; s2 += x * x; s3 += x * x * x; s4 += x * x * x * x;
            t0 += y; t1 += x * y; t2 += x * x * y;
        }
        if (used < Math.Max(6, n / 4)) return false;
        double c00 = s2 * s4 - s3 * s3, c01 = s2 * s3 - s1 * s4, c02 = s1 * s3 - s2 * s2;
        double c11 = s0 * s4 - s2 * s2, c12 = s1 * s2 - s0 * s3, c22 = s0 * s2 - s1 * s1;
        double det = s0 * c00 + s1 * c01 + s2 * c02;
        if (Math.Abs(det) < 1e-6) return false;
        double a = (c00 * t0 + c01 * t1 + c02 * t2) / det, b = (c01 * t0 + c11 * t1 + c12 * t2) / det, c = (c02 * t0 + c12 * t1 + c22 * t2) / det;
        for (int i = 0; i < n; i++) bend[i] = a + b * X(i) + c * X(i) * X(i);
        return true;
    }
}
