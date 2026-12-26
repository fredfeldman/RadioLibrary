using System.Numerics;
using RadioLibrary.Dsp;

namespace RadioLibrary.Demo;

/// <summary>IQ samples of a short wave band where stations send text, over and over.</summary>
public sealed class SimulatedText
{
    public const int Rate = SimulatedBand.Rate;
    public const double Center = 14.08e6;
    private const int SoundRate = 12000, Up = Rate / SoundRate;
    /// <summary>In Hz, where the sounds are made.</summary>
    private const double Pitch = 2000;

    /// <param name="Hz">From the centre, where the receiver must be tuned.</param>
    public sealed record Station(double Hz, DemodMode Mode, string Decoder);

    // Where the signal is, and what the receiver is off so that its sound has the usual pitch
    private const double Morse = -50e3, Psk = -8500, Rtty = 5500, Packet = 25.3e3;
    public static IReadOnlyList<Station> Stations { get; } =
        [new(Morse, DemodMode.Cw, "Morse"), new(Psk - 1000, DemodMode.Digu, "PSK31"), new(Rtty + 2210, DemodMode.Digl, "RTTY"), new(Packet - 1700, DemodMode.Digu, "Packet, 300 baud")];

    private readonly (Complex[] Signal, double Hz)[] _signals;
    private readonly Random _random = new(8);
    private long _sample;

    public SimulatedText()
    {
        Ax25Frame[] frames =
        [
            Ax25Frame.Parse("PA0ABC-9>APRS,WIDE1-1:!5213.50N/00507.25E>088/036/A=000123 on the road")!,
            Ax25Frame.Parse("PA0DEF>APRS:;BALLOON  *092345z5210.00N/00455.00EO270/012/A=032808")!,
            Ax25Frame.Parse("PI1WX>APRS:!5206.10N/00510.60E_220/004g009t050h81b10132")!,
        ];
        _signals =
        [
            (Low(SimulatedModems.Morse("CQ CQ DE PA0ABC PA0ABC K   ", SoundRate, 22, Pitch), false), Morse),
            (Low(SimulatedModems.Psk31("CQ CQ CQ de PA0DEF PA0DEF PA0DEF\nName is Kim, the locator is JO22nf. How do you copy?\n", SoundRate, Pitch), false), Psk),
            // Upside down: this one is for the lower sideband.
            (Low(SimulatedModems.Rtty("RYRYRY CQ CQ DE PI4XYZ PI4XYZ\nUR RST IS 599 599 IN UTRECHT\n", SoundRate, Pitch), true), Rtty),
            (Low([.. frames.SelectMany(f => SimulatedModems.Packet(f, SoundRate, 300, Pitch - 100, Pitch + 100, flags: 25).Concat(new float[3000]))], false), Packet),
        ];
    }

    /// <summary>The sound moved down to 0 Hz.</summary>
    private static Complex[] Low(float[] sound, bool turned)
    {
        var z = sound.Select((v, n) => 2 * v * Complex.FromPolarCoordinates(1, -2 * Math.PI * Pitch * n / SoundRate)).ToArray();
        // What was below 0 is at twice the pitch now, and three samples are a whole turn of that.
        return [.. z.Select((_, n) => (z[n] + z[(n + 1) % z.Length] + z[(n + 2) % z.Length]) / 3).Select(v => turned ? Complex.Conjugate(v) : v)];
    }

    public float[] Next(double seconds)
    {
        var iq = new float[(int)(Rate * seconds) * 2];
        for (int n = 0; n < iq.Length; n += 2, _sample++)
        {
            Complex sum = 0;
            foreach (var (signal, hz) in _signals)
            {
                int at = (int)(_sample / Up % signal.Length);
                double part = (double)(_sample % Up) / Up;
                sum += (signal[at] * (1 - part) + signal[(at + 1) % signal.Length] * part) * Complex.FromPolarCoordinates(0.1, 2 * Math.PI * (hz * _sample / Rate % 1));
            }
            iq[n] = (float)(sum.Real + 0.002 * (_random.NextDouble() + _random.NextDouble() - 1));
            iq[n + 1] = (float)(sum.Imaginary + 0.002 * (_random.NextDouble() + _random.NextDouble() - 1));
        }
        return iq;
    }
}
