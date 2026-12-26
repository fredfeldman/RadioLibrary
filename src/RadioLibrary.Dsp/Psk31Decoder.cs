using System.Numerics;
using System.Text;

namespace RadioLibrary.Dsp;

/// <summary>Reads PSK31, by which radio amateurs type to each other: BPSK with 31.25 baud. Receive it with <see cref="DemodMode.Usb"/> or <see cref="DemodMode.Digu"/>.</summary>
public sealed class Psk31Decoder : TextDecoder
{
    private const double Baud = 31.25;

    // Short for what is frequent. No code has two zeros in a row, and two zeros end each.
    private static readonly string[] Codes = (
        "1010101011 1011011011 1011101101 1101110111 1011101011 1101011111 1011101111 1011111101 1011111111 11101111 11101 1101101111 1011011101 11111 1101110101 1110101011 "
        + "1011110111 1011110101 1110101101 1110101111 1101011011 1101101011 1101101101 1101010111 1101111011 1101111101 1110110111 1101010101 1101011101 1110111011 1011111011 1101111111 "
        + "1 111111111 101011111 111110101 111011011 1011010101 1010111011 101111111 11111011 11110111 101101111 111011111 1110101 110101 1010111 110101111 "
        + "10110111 10111101 11101101 11111111 101110111 101011011 101101011 110101101 110101011 110110111 11110101 110111101 111101101 1010101 111010111 1010101111 "
        + "1010111101 1111101 11101011 10101101 10110101 1110111 11011011 11111101 101010101 1111111 111111101 101111101 11010111 10111011 11011101 10101011 "
        + "11010101 111011101 10101111 1101111 1101101 101010111 110110101 101011101 101110101 101111011 1010101101 111110111 111101111 111111011 1010111111 101101101 "
        + "1011011111 1011 1011111 101111 101101 11 111101 1011011 101011 1101 111101011 10111111 11011 111011 1111 111 "
        + "111111 110111111 10101 10111 101 110111 1111011 1101011 11011111 1011101 111010101 1010110111 110111011 1010110101 1011010111 1110110101").Split(' ');

    private static readonly Dictionary<int, char> Read = Enumerable.Range(0, 128).ToDictionary(n => Convert.ToInt32(Codes[n], 2), n => (char)n);

    /// <summary>The bits of a character. Null if it is not in ASCII.</summary>
    public static string? Varicode(char character) => character < 128 ? Codes[character] : null;

    private readonly Fir _lowI, _lowQ;
    private readonly double _rate, _step;
    private float[] _i = [], _q = [], _i2 = [], _q2 = [];
    private Oscillator _oscillator;
    private double _frequency, _clock, _lineRe, _lineIm;
    private Complex _before, _last, _turn;
    private const int Look = 32;
    private readonly Complex[] _turns = new Complex[Look], _twice = new Complex[Look];
    private int _bits, _at;
    private readonly StringBuilder _text = new();

    /// <param name="frequency">In Hz, the middle of the signal in the sound. It must be within 6 Hz.</param>
    public Psk31Decoder(int sampleRate, double frequency = 1000) : base(sampleRate)
    {
        _frequency = CheckedTone(frequency, sampleRate);
        int down = Math.Max(1, sampleRate / 500);
        (_rate, _step) = ((double)sampleRate / down, Baud * down / sampleRate);
        var taps = FirDesign.LowPass(28, 30, sampleRate, 45);
        (_lowI, _lowQ) = (new(taps, down), new(taps, down));
        Reset();
    }

    /// <summary>In Hz. It follows the signal; setting it starts anew.</summary>
    public double Frequency
    {
        get => Volatile.Read(ref _frequency);
        set { Volatile.Write(ref _frequency, CheckedTone(value, SampleRate)); Reset(); }
    }

    /// <summary>Follows a signal that drifts.</summary>
    public bool FollowsFrequency { get; set; } = true;

    /// <summary>From 0 to 1, how clearly the phase has only two directions.</summary>
    public double Quality => _turn.Magnitude;

    public override bool HasSignal => Quality > 0.5;

    public override void Reset()
    {
        _oscillator = new();
        _oscillator.Tune(_frequency, SampleRate);
        (_clock, _lineRe, _lineIm, _before, _last, _turn, _bits) = (0, 0, 0, 0, 0, 0, 0);
        Array.Clear(_turns);
        Array.Clear(_twice);
        _text.Clear();
    }

    public override string Process(ReadOnlySpan<float> sound)
    {
        // In short pieces, so that a new frequency counts soon.
        for (int at = 0; at < sound.Length; at += 2048) Take(sound.Slice(at, Math.Min(2048, sound.Length - at)));
        string text = _text.ToString();
        _text.Clear();
        return text;
    }

    private void Take(ReadOnlySpan<float> sound)
    {
        if (_i.Length == 0) (_i, _q, _i2, _q2) = (new float[2048], new float[2048], new float[2049], new float[2049]);
        for (int n = 0; n < sound.Length; n++)
        {
            var z = (float.IsFinite(sound[n]) ? sound[n] : 0) * _oscillator.Next();
            (_i[n], _q[n]) = ((float)z.Real, (float)z.Imaginary);
        }
        int count = _lowI.Process(_i.AsSpan(0, sound.Length), _i2);
        _lowQ.Process(_q.AsSpan(0, sound.Length), _q2);
        for (int n = 0; n < count; n++)
        {
            var z = new Complex(_i2[n], _q2[n]);
            // The strength falls to nothing between two symbols where the phase turns, so it swings with the symbols.
            _clock += _step;
            double power = z.Real * z.Real + z.Imaginary * z.Imaginary, angle = -2 * Math.PI * _clock, slow = _step / 40;
            (_lineRe, _lineIm) = (_lineRe + (power * Math.Cos(angle) - _lineRe) * slow, _lineIm + (power * Math.Sin(angle) - _lineIm) * slow);
            if (_clock >= 1)
            {
                _clock -= 1;
                double t = 1 - Math.Clamp(_clock / _step, 0, 1);
                Symbol(_before + (z - _before) * t);
                double shift = 0.1 * Math.Atan2(_lineIm, _lineRe) / (2 * Math.PI), c = Math.Cos(2 * Math.PI * shift), s = -Math.Sin(2 * Math.PI * shift);
                _clock += shift;
                (_lineRe, _lineIm) = (_lineRe * c - _lineIm * s, _lineRe * s + _lineIm * c);
            }
            _before = z;
        }
    }

    private void Symbol(Complex z)
    {
        var turn = z * Complex.Conjugate(_last);
        _last = z;
        double size = turn.Magnitude;
        // Twice the angle: whether the phase has turned over or not is the same then.
        var twice = size < 1e-16 ? 0 : turn * turn / (size * size);
        int at = _at++ % Look;
        (_turns[at], _twice[at]) = (turn, twice);
        _turn = 0;
        foreach (var one in _twice) _turn += one / Look;
        double off = _turn.Phase / 2;
        if (HasSignal && FollowsFrequency)
        {
            double frequency = _frequency + 0.03 * off * Baud / (2 * Math.PI);
            if (frequency > 50 && frequency < SampleRate / 2.0 - 50)
            {
                Volatile.Write(ref _frequency, frequency);
                _oscillator.Tune(frequency, SampleRate);
            }
        }
        // The one in the middle, as what comes before and after tells whether it is a signal.
        if (!HasSignal) { _bits = 0; return; }
        turn = _turns[(at + Look / 2) % Look];
        turn *= Complex.FromPolarCoordinates(1, -off);
        _bits = (_bits << 1 | (turn.Real > 0 ? 1 : 0)) & 0xFFFFF;
        if ((_bits & 3) != 0) return;
        int code = _bits >> 2;
        _bits = 0;
        if (code == 0 || !Read.TryGetValue(code, out char c)) return;
        // Line ends as they come: some send only a carriage return.
        if (c is >= ' ' and < (char)127 or '\n' or '\r' or '\b') _text.Append(c);
    }
}
