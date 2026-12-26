using RadioLibrary.Dsp;

namespace RadioLibrary.Demo;

/// <summary>IQ samples of a band with one station for each mode, really modulated, so that the receiver has work to do.</summary>
public sealed class SimulatedBand
{
    public const int Rate = 240000;
    public const double Center = 145e6;

    public static IReadOnlyList<(double Hz, DemodMode Mode)> Stations { get; } =
        [(-90e3, DemodMode.Am), (-55e3, DemodMode.Nfm), (-20e3, DemodMode.Usb), (10e3, DemodMode.Cw), (35e3, DemodMode.Lsb), (75e3, DemodMode.Nfm)];

    /// <summary>In Hz, the CTCSS tone of those with FM.</summary>
    private const double Tone = 100;

    /// <summary>Without names, for the analyzer to find out.</summary>
    public static IReadOnlyList<(double Hz, SignalKind Kind, double SymbolRate, double Shift)> Data { get; } =
        [(-110e3, SignalKind.Ook, 300, 0), (55e3, SignalKind.Fsk2, 1200, 1200), (100e3, SignalKind.Qpsk, 2400, 0)];

    // Two seconds that repeat
    private readonly System.Numerics.Complex[][] _data = [.. Data.Select(d => SimulatedSignals.Make(d.Kind, Rate, 2, d.SymbolRate, d.Shift))];
    private readonly Random _random = new(3);
    private readonly double[] _phases = new double[Stations.Count];
    private long _sample;

    public float[] Next(double seconds)
    {
        var iq = new float[(int)(Rate * seconds) * 2];
        for (int n = 0; n < iq.Length; n += 2, _sample++)
        {
            double t = (double)_sample / Rate, i = 0, q = 0;
            for (int s = 0; s < Stations.Count; s++)
            {
                var (hz, mode) = Stations[s];
                // Three tones that come and go, a different chord for each station.
                double sound = 0, turned = 0, root = 300 + 90 * s;
                for (int k = 1; k <= 3; k++)
                {
                    double loud = 0.33 * Math.Max(0, Math.Sin(2 * Math.PI * (0.4 + 0.13 * k) * t + s + k)), a = 2 * Math.PI * root * (1 + k * 0.5) * t;
                    sound += loud * Math.Sin(a);
                    turned -= loud * Math.Cos(a);
                }
                double re = 0, im = 0, swing = 0;
                switch (mode)
                {
                    case DemodMode.Am: re = 1 + 0.8 * sound; break;
                    case DemodMode.Nfm: (re, swing) = (1, 4000 * sound + 500 * Math.Sin(2 * Math.PI * Tone * t)); break;
                    case DemodMode.Cw: re = "101010001110111011100010101000000"[(int)(t * 12) % 33] - '0'; break;
                    default: (re, im) = (sound, mode == DemodMode.Usb ? turned : -turned); break;
                }
                _phases[s] = (_phases[s] + (hz + swing) / Rate) % 1;
                double c = Math.Cos(2 * Math.PI * _phases[s]), d = Math.Sin(2 * Math.PI * _phases[s]);
                i += 0.05 * (re * c - im * d);
                q += 0.05 * (re * d + im * c);
            }
            for (int d = 0; d < Data.Count; d++)
            {
                var z = _data[d][_sample % _data[d].Length] * System.Numerics.Complex.FromPolarCoordinates(0.03, 2 * Math.PI * (Data[d].Hz * t % 1));
                (i, q) = (i + z.Real, q + z.Imaginary);
            }
            iq[n] = (float)(i + 0.0004 * (_random.NextDouble() + _random.NextDouble() - 1));
            iq[n + 1] = (float)(q + 0.0004 * (_random.NextDouble() + _random.NextDouble() - 1));
        }
        return iq;
    }
}
