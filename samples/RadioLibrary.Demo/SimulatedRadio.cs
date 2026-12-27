namespace RadioLibrary.Demo;

/// <param name="Offset">In Hz from the middle of the band.</param>
/// <param name="Width">In Hz.</param>
/// <param name="Duty">Part of the time it is on the air.</param>
/// <param name="Wobble">In Hz, how far speech or music moves it.</param>
public sealed record Signal(double Offset, double Width, double Level, double Duty = 1, double Wobble = 0);

/// <param name="shape">In dB, how uneven the receiver makes it, from -1 at the lower end of the span to 1.</param>
/// <summary>Makes spectra of a band with noise and a few signals.</summary>
public sealed class SimulatedRadio(double bandCenter, double span, int bins, double noise, IReadOnlyList<Signal> signals, Func<double, double>? shape = null)
{
    private readonly Random _random = new(1);
    private readonly float[] _power = new float[bins];
    private double _time;

    public double Span => span;

    /// <summary>One spectrum in dB. Signals stay at their frequencies when the centre moves.</summary>
    public float[] Next(double center, double seconds)
    {
        _time += seconds;
        double binHz = span / bins, start = center - span / 2;
        Array.Clear(_power);
        for (int s = 0; s < signals.Count; s++)
        {
            var signal = signals[s];
            if (signal.Duty < 1 && (_time * 0.35 + s * 0.37) % 1 > signal.Duty) continue;
            double move = signal.Wobble * (Math.Sin(_time * 9 + s) * 0.6 + (_random.NextDouble() - 0.5) * 0.8);
            double at = (bandCenter + signal.Offset + move - start) / binHz, half = Math.Max(signal.Width / binHz / 2, 0.6);
            for (int i = Math.Max(0, (int)(at - half * 2.5)); i <= Math.Min(bins - 1, (int)(at + half * 2.5) + 1); i++)
            {
                double edge = Math.Max(0, Math.Abs(i - at) / half - 0.8);
                _power[i] += (float)Math.Pow(10, (signal.Level - 60 * edge * edge) / 10);
            }
        }
        var levels = new float[bins];
        double floor = Math.Pow(10, noise / 10);
        // Noise power of one FFT follows the exponential distribution, and so does a wide modulated signal.
        for (int i = 0; i < bins; i++)
            levels[i] = (float)(10 * Math.Log10((floor + _power[i]) * -Math.Log(1 - _random.NextDouble()) + 1e-20) + (shape?.Invoke(2.0 * i / bins - 1) ?? 0));
        return levels;
    }
}
