using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>
/// Lays the symbols of a data signal over each other. The wider the eye between the traces is open, the easier it is to tell
/// the symbols apart. The best moment for that is in the middle.
/// </summary>
/// <remarks>
/// For FSK, feed it with the sound of <see cref="Dsp.DemodMode.Nfm"/> without de-emphasis; for PSK with
/// <see cref="Dsp.SymbolTracker.Waveform"/>. It finds the clock by itself, but must be told the symbol rate.
/// </remarks>
public sealed class EyeDiagram : SampleDisplay
{
    private readonly HeatBitmap _bitmap = new();
    // Each with where in time its first sample lies: up to one sample before the left edge
    private readonly Queue<(float[] A, float[] B, double Early)> _traces = new();
    private float[] _ringA = [], _ringB = [];
    private float _lastA, _lastB;
    private double _step, _clock, _re, _im;
    private long _at;
    private int _length, _most, _symbols, _since;
    private bool _two;
    private AudioChannels _channels;

    public static readonly DependencyProperty SymbolRateProperty = Register<EyeDiagram, double>(nameof(SymbolRate), 1200.0, true, RfDisplay.Positive);
    /// <summary>In symbols per second, within a tenth of a percent. There must be at least three samples for each.</summary>
    [Category("Data")] public double SymbolRate { get => Get<double>(SymbolRateProperty); set => SetValue(SymbolRateProperty, value); }

    public static readonly DependencyProperty SymbolsProperty = Register<EyeDiagram, int>(nameof(Symbols), 2, true, v => v is >= 1 and <= 16);
    /// <summary>How many the plot shows from left to right.</summary>
    [Category("Scale")] public int Symbols { get => Get<int>(SymbolsProperty); set => SetValue(SymbolsProperty, value); }

    public static readonly DependencyProperty TraceCountProperty = Register<EyeDiagram, int>(nameof(TraceCount), 100, valid: v => v is >= 1 and <= 2000);
    /// <summary>How many are laid over each other.</summary>
    [Category("Data")] public int TraceCount { get => Get<int>(TraceCountProperty); set => SetValue(TraceCountProperty, value); }

    public static readonly DependencyProperty ChannelsProperty = Register<EyeDiagram, AudioChannels>(nameof(Channels), AudioChannels.Both, true);
    /// <summary>What to show of two channels: I is the left, Q the right.</summary>
    [Category("Data")] public AudioChannels Channels { get => Get<AudioChannels>(ChannelsProperty); set => SetValue(ChannelsProperty, value); }

    public static readonly DependencyProperty PaletteProperty = Register<EyeDiagram, RfPalette>(nameof(Palette), RfPalette.FromColors("Tube", Color.FromRgb(10, 60, 90), Color.FromRgb(60, 190, 240), Color.FromRgb(235, 250, 255)), valid: v => v is not null);
    /// <summary>From where few traces run to where many do.</summary>
    [Category("Look")] public RfPalette Palette { get => Get<RfPalette>(PaletteProperty); set => SetValue(PaletteProperty, value); }

    private protected override void Restart()
    {
        (_length, _at, _clock, _re, _im, _since) = (0, 0, 0, 0, 0, 0);
        _traces.Clear();
    }

    private protected override void Begin()
    {
        (_most, _symbols, _channels) = (TraceCount, Symbols, Channels);
        _two = _channels == AudioChannels.Both && ChannelCount > 1;
        _step = SymbolRate / SampleRate;
        if (_length != 0 || _step > 1 / 3.0) return;
        _length = (int)Math.Ceiling(_symbols / _step) + 3;
        (_ringA, _ringB) = (new float[_length], new float[_length]);
    }

    internal int Traces => _traces.Count;

    /// <summary>In the middle, how far from 0 the closest trace is, as a part of the farthest. For signals with two levels.</summary>
    internal double Opening
    {
        get
        {
            var middle = _traces.Select(t => Math.Abs(At(t.A, (_symbols / 2.0) / _step + t.Early))).ToArray();
            return middle.Length == 0 ? 0 : middle.Min() / middle.Max();
            static double At(float[] v, double n) => v[(int)n] + (v[(int)n + 1] - v[(int)n]) * (n - (int)n);
        }
    }

    private protected override bool Take(float first, float second)
    {
        if (_length == 0) return false;
        float a = _channels switch { AudioChannels.Right => second, AudioChannels.Mix => (first + second) / 2, _ => first };
        int slot = (int)(_at++ % _length);
        (_ringA[slot], _ringB[slot]) = (a, second);

        // It moves most between two symbols, and that comes once for each.
        double move = (a - _lastA) * (a - _lastA) + (_two ? (second - _lastB) * (second - _lastB) : 0);
        (_lastA, _lastB) = (a, second);
        _clock += _step;
        // The difference belongs to the time half a sample ago.
        double angle = -2 * Math.PI * (_clock - _step / 2), slow = _step / 48;
        (_re, _im) = (_re + (move * Math.Cos(angle) - _re) * slow, _im + (move * Math.Sin(angle) - _im) * slow);
        if (_clock >= 1) { _clock -= 1; _since++; }

        // A trace ends in the middle of a symbol, or between two if it shows an odd number: so there is always one in the middle.
        double border = -Math.Atan2(_im, _re) / (2 * Math.PI), end = border + (_symbols % 2 == 0 ? 0.5 : 0);
        double late = _clock - end;
        late -= Math.Floor(late);
        if (late >= _step || _since < _symbols || _at < _length + 32 / _step) return false;
        _since = 0;
        var (copyA, copyB) = (new float[_length], _two ? new float[_length] : []);
        for (int n = 0; n < _length; n++)
        {
            int from = (int)((_at + n) % _length);
            copyA[n] = _ringA[from];
            if (_two) copyB[n] = _ringB[from];
        }
        // From the last sample back to the right edge, and from there to the left one
        _traces.Enqueue((copyA, copyB, _length - 1 - (late + _symbols) / _step));
        while (_traces.Count > _most) _traces.Dequeue();
        return true;
    }

    private double RangeNow => !double.IsNaN(Range) ? Range
        : _traces.Count == 0 ? 1 : Math.Max(1e-9, 1.15 * _traces.Max(t => Math.Max(t.A.Max(Math.Abs), t.B.Length == 0 ? 0 : t.B.Max(Math.Abs))));

    private protected override void DrawGrid(DrawingContext dc, Rect plot, Pen? pen)
    {
        // At the middle of each symbol
        int all = Symbols;
        for (int n = 0; n <= all; n++) if (all % 2 == 0 || n < all) GridLine(dc, plot, pen, (n + (all % 2 == 0 ? 0 : 0.5)) / all, true);
        foreach (double part in new[] { 0, 0.25, 0.5, 0.75, 1 }) GridLine(dc, plot, pen, part, false);
    }

    private protected override string? Readout => _step > 1 / 3.0 ? "Too few samples for each symbol" : string.Create(CultureInfo.InvariantCulture, $"{SymbolRate:0.#} symbols/s");

    private protected override void DrawData(DrawingContext dc, Rect plot, int width, int height)
    {
        if (_traces.Count == 0) return;
        _bitmap.Begin(width, height);
        double range = RangeNow, each = width * _step / _symbols, scale = height / 2.0 / range;
        // As bright with many traces as with few
        float heat = (float)(6 / Math.Sqrt(_traces.Count * (_two ? 2 : 1)) / 2);
        foreach (var (a, b, early) in _traces)
        {
            Draw(a, early);
            if (b.Length > 0) Draw(b, early);
        }
        dc.DrawImage(_bitmap.End(HeatBitmap.Fade(Palette), true), plot);

        void Draw(float[] v, double early)
        {
            for (int n = 1; n < v.Length; n++)
                _bitmap.Line((n - 1 - early) * each, height / 2.0 - v[n - 1] * scale, (n - early) * each, height / 2.0 - v[n] * scale, heat);
        }
    }
}
