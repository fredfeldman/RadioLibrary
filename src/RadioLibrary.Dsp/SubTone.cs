using System.Globalization;

namespace RadioLibrary.Dsp;

/// <summary>
/// What two-way radios and repeaters send below the voice to tell who is meant: a tone (CTCSS, also called PL), or a code
/// (DCS, also called DPL).
/// </summary>
public sealed record SubTone
{
    /// <summary>The usual tones of CTCSS, in Hz.</summary>
    public static IReadOnlyList<double> Tones { get; } =
    [
        67.0, 69.3, 71.9, 74.4, 77.0, 79.7, 82.5, 85.4, 88.5, 91.5, 94.8, 97.4, 100.0, 103.5, 107.2, 110.9, 114.8, 118.8, 123.0, 127.3,
        131.8, 136.5, 141.3, 146.2, 151.4, 156.7, 159.8, 162.2, 165.5, 167.9, 171.3, 173.8, 177.3, 179.9, 183.5, 186.2, 189.9, 192.8,
        196.6, 199.5, 203.5, 206.5, 210.7, 218.1, 225.7, 229.1, 233.6, 241.8, 250.3, 254.1,
    ];

    /// <summary>The usual codes of DCS, as they are written: 23 is 023. Their digits go from 0 to 7.</summary>
    public static IReadOnlyList<int> Codes { get; } =
    [
        23, 25, 26, 31, 32, 36, 43, 47, 51, 53, 54, 65, 71, 72, 73, 74, 114, 115, 116, 122, 125, 131, 132, 134, 143, 145, 152, 155, 156, 162,
        165, 172, 174, 205, 212, 223, 225, 226, 243, 244, 245, 246, 251, 252, 255, 261, 263, 265, 266, 271, 274, 306, 311, 315, 325, 331, 332,
        343, 346, 351, 356, 364, 365, 371, 411, 412, 413, 423, 431, 432, 445, 446, 452, 454, 455, 462, 464, 465, 466, 503, 506, 516, 523, 526,
        532, 546, 565, 606, 612, 624, 627, 631, 632, 654, 662, 664, 703, 712, 723, 731, 732, 734, 743, 754,
    ];

    private static readonly Dictionary<int, int> ByPattern = [];

    static SubTone()
    {
        foreach (int code in Codes) ByPattern.TryAdd(Turned(Word(code)), code);
    }

    private SubTone(double hertz, int code) => (Hertz, Code) = (hertz, code);

    /// <summary>The tone in Hz, or 0 for a code.</summary>
    public double Hertz { get; }

    /// <summary>The code as it is written, or 0 for a tone.</summary>
    public int Code { get; }

    /// <param name="hertz">From 60 to 260. The nearest of <see cref="Tones"/> is taken.</param>
    public static SubTone Ctcss(double hertz)
    {
        if (!(hertz is >= 60 and <= 260)) throw new ArgumentOutOfRangeException(nameof(hertz), "60 to 260 Hz.");
        return new(Tones.MinBy(t => Math.Abs(t - hertz)), 0);
    }

    /// <param name="code">One of <see cref="Codes"/>.</param>
    /// <param name="inverted">Sent upside down. Each code is then the same as another one, which is what you get: 023 inverted is 047.</param>
    public static SubTone Dcs(int code, bool inverted = false)
    {
        if (!Codes.Contains(code)) throw new ArgumentOutOfRangeException(nameof(code), "That is none of the usual codes.");
        return new(0, inverted ? ByPattern.GetValueOrDefault(Turned(Word(code) ^ 0x7FFFFF), code) : code);
    }

    /// <summary>"100.0 Hz" or "D023".</summary>
    public override string ToString() => Code > 0 ? "D" + Code.ToString("000", CultureInfo.InvariantCulture) : Hertz.ToString("0.0", CultureInfo.InvariantCulture) + " Hz";

    /// <summary>The 23 bits that are sent over and over, the lowest first: the digits, 100, and 11 check bits after Golay.</summary>
    internal static int Word(int code)
    {
        int low = 0x800 | (code / 100 % 10) << 6 | (code / 10 % 10) << 3 | code % 10, check = low << 11;
        for (int n = 22; n >= 11; n--) if ((check >> n & 1) != 0) check ^= 0xC75 << n - 11;
        return check << 12 | low;
    }

    /// <summary>Nobody can tell where the word begins. So this is the same for all its beginnings.</summary>
    internal static int Turned(int word) => Enumerable.Range(0, 23).Min(n => (word >> n | word << 23 - n) & 0x7FFFFF);

    internal static SubTone? FromPattern(int word) => ByPattern.TryGetValue(Turned(word), out int code) ? new(0, code) : null;
}

/// <summary>Finds a <see cref="SubTone"/> in the signal of an FM discriminator.</summary>
internal sealed class SubToneDecoder
{
    private const double BitRate = 134.4, Word = 23 / BitRate;
    private const int Steps = 8;            // per bit
    private const double LeastSwing = 150;  // in Hz

    private readonly Fir _low;
    private readonly double _rate;
    private readonly float[] _ring;
    private readonly double[] _samples, _window;
    private float[] _lowered = [];
    private int _at, _until, _missed;
    private SubTone? _found, _before;

    public SubToneDecoder(double rate)
    {
        int down = Math.Max(1, (int)(rate / 2500));
        _low = new(FirDesign.LowPass(290, 90, rate, 50), down);
        _rate = rate / down;
        // Two words of DCS, and enough to tell the closest tones apart.
        int size = (int)Math.Ceiling(2 * Word * _rate) & ~1;
        (_ring, _samples) = (new float[size], new double[size]);
        _window = Fft.Window(FftWindow.Hann, size / 2);
        _until = size;
    }

    /// <summary>What is sent now, or null.</summary>
    public SubTone? Found => Volatile.Read(ref _found);

    /// <param name="deviation">In Hz, what a value of 1 stands for.</param>
    public void Process(ReadOnlySpan<float> discriminator, double deviation)
    {
        int room = _low.MaxOutput(discriminator.Length) + 1;
        if (_lowered.Length < room) _lowered = new float[room];
        int count = _low.Process(discriminator, _lowered);
        for (int n = 0; n < count; n++)
        {
            _ring[_at] = (float)(_lowered[n] * deviation);
            _at = (_at + 1) % _ring.Length;
            if (--_until > 0) continue;
            _until = (int)(_rate / 20);
            Decide(Look());
        }
    }

    /// <summary>Noise may look like something once, but not three times. And something may be lost in noise for a moment.</summary>
    private void Decide(SubTone? now)
    {
        if (now is not null && now == _before && ++_seen >= 2) { Volatile.Write(ref _found, now); _missed = 0; }
        else if (now != _before) _seen = 0;
        if (now is null || now != _found) { if (++_missed >= 3) Volatile.Write(ref _found, null); }
        else _missed = 0;
        _before = now;
    }

    private int _seen;

    private SubTone? Look()
    {
        double mean = 0, power = 0;
        for (int n = 0; n < _samples.Length; n++) mean += _samples[n] = _ring[(_at + n) % _ring.Length];
        mean /= _samples.Length;
        for (int n = 0; n < _samples.Length; n++) power += (_samples[n] -= mean) * _samples[n];
        power /= _samples.Length;
        if (power < LeastSwing * LeastSwing / 2) return null;
        return Code(power) ?? Tone(power);
    }

    private SubTone? Code(double power)
    {
        // Laid over itself in the time of one word, only the code is left.
        const int slots = 23 * Steps;
        Span<double> sum = stackalloc double[slots];
        Span<int> count = stackalloc int[slots];
        sum.Clear();
        count.Clear();
        for (int n = 0; n < _samples.Length; n++)
        {
            double turns = n / (_rate * Word);
            int slot = (int)((turns - Math.Floor(turns)) * slots) % slots;
            sum[slot] += _samples[n];
            count[slot]++;
        }
        for (int n = 0; n < slots; n++) if (count[n] > 0) sum[n] /= count[n];

        double best = 0;
        int word = 0;
        Span<double> bits = stackalloc double[23];
        for (int phase = 0; phase < Steps; phase++)
        {
            double middle = 0, high = 0, low = 0;
            for (int b = 0; b < 23; b++)
            {
                double v = 0;
                for (int n = 0; n < Steps; n++) v += sum[(b * Steps + phase + n) % slots];
                middle += (bits[b] = v / Steps) / 23;
            }
            int now = 0, ones = 0;
            for (int b = 0; b < 23; b++)
            {
                if (bits[b] > middle) { now |= 1 << b; ones++; high += bits[b]; }
                else low += bits[b];
            }
            if (ones is 0 or 23) continue;
            // The part of the power that two levels explain, which is all of it for a clean code.
            double swing = high / ones - low / (23 - ones), part = swing * swing * ones * (23 - ones) / (23 * 23) / power;
            if (part > best) (best, word) = (part, now);
        }
        return best > 0.5 ? SubTone.FromPattern(word) : null;
    }

    private SubTone? Tone(double power)
    {
        int half = _samples.Length / 2;
        double sum = _window.Sum(), best = 0, bestTone = 0, turn = 0;
        foreach (double tone in SubTone.Tones)
        {
            // Two halves: how far the second is turned against the first tells the frequency to a tenth of a Hz.
            double step = 2 * Math.PI * tone / _rate;
            double re1 = 0, im1 = 0, re2 = 0, im2 = 0;
            for (int n = 0; n < half; n++)
            {
                double c = Math.Cos(step * n) * _window[n], s = -Math.Sin(step * n) * _window[n];
                (re1, im1, re2, im2) = (re1 + _samples[n] * c, im1 + _samples[n] * s, re2 + _samples[n + half] * c, im2 + _samples[n + half] * s);
            }
            double here = (re1 * re1 + im1 * im1 + re2 * re2 + im2 * im2) / (sum * sum);
            if (here <= best) continue;
            (best, bestTone) = (here, tone);
            turn = Math.IEEERemainder(Math.Atan2(re1 * im2 - im1 * re2, re1 * re2 + im1 * im2) - step * half, 2 * Math.PI);
        }
        double hz = bestTone + turn * _rate / (2 * Math.PI * half), nearest = SubTone.Tones.MinBy(t => Math.Abs(t - hz));
        // The power of one tone: twice the square of each half, of which there are two.
        return best < 0.35 * power || Math.Abs(nearest - hz) > 1.2 || best < LeastSwing * LeastSwing / 2 ? null : SubTone.Ctcss(nearest);
    }
}
