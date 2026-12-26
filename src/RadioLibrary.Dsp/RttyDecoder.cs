using System.Text;

namespace RadioLibrary.Dsp;

/// <summary>Reads radio teletype: two tones and five bits for each letter.</summary>
/// <remarks>
/// Radio amateurs send it with 45.45 baud and a shift of 170 Hz, and receive it with <see cref="DemodMode.Lsb"/> or
/// <see cref="DemodMode.Digl"/>. With USB, set <see cref="IsReversed"/>.
/// </remarks>
public sealed class RttyDecoder : TextDecoder
{
    // By the five bits, of which the first sent is the lowest. 27 and 31 change between the two.
    private const string Letters = "\0E\nA SIU\rDRJNFCKTZLWHYPQOBG\0MXV\0", Figures = "\03\n- '87\r$4\a,!:(5\")2#6019?&\0./;\0";
    private const int ToFigures = 27, ToLetters = 31;

    /// <summary>The five bits of each letter, as they are sent. What teletype does not have is left out.</summary>
    public static IReadOnlyList<int> Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var codes = new List<int> { ToLetters };
        bool figures = false;
        foreach (char c in text.ToUpperInvariant())
        {
            int letter = c == '\0' ? -1 : Letters.IndexOf(c), figure = c == '\0' ? -1 : Figures.IndexOf(c);
            if (letter < 0 && figure < 0) continue;
            if (letter < 0 && !figures || figure < 0 && figures) codes.Add((figures = !figures) ? ToFigures : ToLetters);
            codes.Add(figures ? figure : letter);
            // Many receivers go back to letters after a space.
            if (c == ' ') figures = false;
            if (c == ' ') codes.Add(ToLetters);
        }
        return codes;
    }

    private readonly double _bit;
    private readonly int _every;
    private readonly double[] _values = new double[7];
    private ToneWindow _mark = null!, _space = null!;
    private double _center, _shift, _before, _next, _quality;
    private long _now, _start;
    private int _index = -1;
    private bool _figures;
    private readonly StringBuilder _text = new();
    // The first codes, until it is certain that they are no noise
    private readonly List<int> _held = [];

    /// <param name="center">In Hz, the middle between the two tones.</param>
    /// <param name="shift">In Hz, between the two tones.</param>
    /// <param name="baud">Bits per second.</param>
    public RttyDecoder(int sampleRate, double center = 2210, double shift = 170, double baud = 45.45) : base(sampleRate)
    {
        if (!(baud is >= 20 and <= 600)) throw new ArgumentOutOfRangeException(nameof(baud));
        if (!(shift >= 20) || center - shift / 2 <= 0 || center + shift / 2 >= sampleRate / 2.0) throw new ArgumentOutOfRangeException(nameof(shift));
        (_center, _shift, _bit) = (center, shift, sampleRate / baud);
        _every = Math.Max(1, (int)(_bit / 40));
        Reset();
    }

    /// <summary>In Hz, the middle between the two tones. Setting it starts anew.</summary>
    public double Center
    {
        get => _center;
        set
        {
            if (value - _shift / 2 <= 0 || value + _shift / 2 >= SampleRate / 2.0 || !double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            _center = value;
            Reset();
        }
    }

    /// <summary>The higher tone rests, and not the lower one.</summary>
    public bool IsReversed { get; set; }

    /// <summary>Goes back to letters after each space, as most programs do. Then figures that follow a space need their sign again.</summary>
    public bool UnshiftsOnSpace { get; set; } = true;

    public override bool HasSignal => _quality > 0.75;

    public override void Reset()
    {
        int length = (int)Math.Round(_bit);
        (_mark, _space) = (new(_center - _shift / 2, length, SampleRate), new(_center + _shift / 2, length, SampleRate));
        (_index, _quality, _figures, _before) = (-1, 0, false, 0);
        _text.Clear();
        _held.Clear();
    }

    public override string Process(ReadOnlySpan<float> sound)
    {
        foreach (float s in sound)
        {
            float v = float.IsFinite(s) ? s : 0;
            double mark = _mark.Next(v), space = _space.Next(v);
            if (++_now % _every != 0) continue;
            if (IsReversed) (mark, space) = (space, mark);
            double sum = mark * mark + space * space, value = sum > 1e-14 ? (mark * mark - space * space) / sum : 0;
            Take(value);
            _before = value;
        }
        string text = _text.ToString();
        _text.Clear();
        return text;
    }

    private void Take(double value)
    {
        if (_index < 0)
        {
            // From rest to the first bit. The window is half in each now, and half a bit later it holds just that bit.
            if (_before > 0 && value < 0) (_index, _start, _next) = (0, _now, _bit * 0.5);
            return;
        }
        if (_now - _start < _next) return;
        _values[_index++] = value;
        _next += _bit;
        // The first bit must be there still, or it was a click.
        if (_index == 1 && value > -0.2) { _index = -1; return; }
        if (_index < 7) return;
        _index = -1;
        double sure = _values.Average(Math.Abs);
        _quality += (sure - _quality) * 0.35;
        // At least one bit of rest at the end
        if (_values[6] < 0.2) { _quality *= 0.8; _held.Clear(); return; }
        int code = 0;
        for (int n = 0; n < 5; n++) if (_values[n + 1] > 0) code |= 1 << n;
        if (!HasSignal)
        {
            if (sure < 0.75) _held.Clear(); else _held.Add(code);
            return;
        }
        foreach (int held in _held) Write(held);
        _held.Clear();
        // Noise has about 0.5.
        if (sure > 0.7) Write(code);
    }

    private void Write(int code)
    {
        if (code is ToFigures or ToLetters) { _figures = code == ToFigures; return; }
        char c = (_figures ? Figures : Letters)[code];
        if (c == ' ' && UnshiftsOnSpace) _figures = false;
        if (c is not ('\0' or '\a' or '\r')) _text.Append(c);
    }
}
