using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>What starts a sweep of an <see cref="Oscilloscope"/>.</summary>
public enum ScopeTrigger
{
    /// <summary>Nothing: one sweep follows the other.</summary>
    None,
    /// <summary>The signal goes up through the level.</summary>
    Rising,
    /// <summary>The signal goes down through the level.</summary>
    Falling,
}

/// <summary>Sound, or I and Q, over the time. A trigger lets what repeats stand still.</summary>
public sealed class Oscilloscope : SampleDisplay
{
    private readonly HeatBitmap _left = new(), _right = new();
    private float[] _ringA = [], _ringB = [], _shownA = [], _shownB = [];
    private long _at, _start = -1, _free;
    private float _before;
    private double _fraction, _shownFraction, _range = 1;
    private int _window, _lead, _rate = 48000;
    private ScopeTrigger _trigger;
    private float _level;
    private AudioChannels _channels;
    private bool _two;

    public static readonly DependencyProperty TimeSpanProperty = Register<Oscilloscope, double>(nameof(TimeSpan), 10.0, true, v => v is >= 0.01 and <= 2000);
    /// <summary>In ms, what the plot shows from left to right.</summary>
    [Category("Scale")] public double TimeSpan { get => Get<double>(TimeSpanProperty); set => SetValue(TimeSpanProperty, value); }

    public static readonly DependencyProperty TriggerProperty = Register<Oscilloscope, ScopeTrigger>(nameof(Trigger), ScopeTrigger.Rising, true);
    /// <summary>What starts a sweep. After a tenth of a second without it, one starts by itself.</summary>
    [Category("Trigger")] public ScopeTrigger Trigger { get => Get<ScopeTrigger>(TriggerProperty); set => SetValue(TriggerProperty, value); }

    public static readonly DependencyProperty TriggerLevelProperty = Register<Oscilloscope, double>(nameof(TriggerLevel), 0.0, valid: RfDisplay.Finite);
    [Category("Trigger")] public double TriggerLevel { get => Get<double>(TriggerLevelProperty); set => SetValue(TriggerLevelProperty, value); }

    public static readonly DependencyProperty TriggerPositionProperty = Register<Oscilloscope, double>(nameof(TriggerPosition), 0.1, true, v => v is >= 0 and <= 1);
    /// <summary>Where in the plot the trigger lies: 0 is the left edge, 1 the right.</summary>
    [Category("Trigger")] public double TriggerPosition { get => Get<double>(TriggerPositionProperty); set => SetValue(TriggerPositionProperty, value); }

    public static readonly DependencyProperty ChannelsProperty = Register<Oscilloscope, AudioChannels>(nameof(Channels), AudioChannels.Both, true);
    /// <summary>What to show of two channels. The trigger looks at the first that is shown.</summary>
    [Category("Data")] public AudioChannels Channels { get => Get<AudioChannels>(ChannelsProperty); set => SetValue(ChannelsProperty, value); }

    public static readonly DependencyProperty TraceBrushProperty = Register<Oscilloscope, Brush?>(nameof(TraceBrush), RfDisplay.Solid(255, 110, 240, 150));
    [Category("Look")] public Brush? TraceBrush { get => Get<Brush?>(TraceBrushProperty); set => SetValue(TraceBrushProperty, value); }

    public static readonly DependencyProperty RightBrushProperty = Register<Oscilloscope, Brush?>(nameof(RightBrush), RfDisplay.Solid(255, 250, 170, 70));
    /// <summary>The second channel, or Q.</summary>
    [Category("Look")] public Brush? RightBrush { get => Get<Brush?>(RightBrushProperty); set => SetValue(RightBrushProperty, value); }

    private protected override void Restart()
    {
        (_window, _start, _at, _free, _before, _range) = (0, -1, 0, 0, 0, 1);
        (_shownA, _shownB) = ([], []);
    }

    private protected override void Begin()
    {
        (_trigger, _level, _channels, _rate) = (Trigger, (float)TriggerLevel, Channels, SampleRate);
        _two = _channels == AudioChannels.Both && ChannelCount > 1;
        if (_window != 0) return;
        _window = Math.Max(2, (int)Math.Round(TimeSpan / 1000 * SampleRate) + 1);
        _lead = (int)(TriggerPosition * (_window - 1));
        // One more on each side, as the trigger lies between two samples.
        (_ringA, _ringB) = (new float[_window + 2], new float[_window + 2]);
    }

    /// <summary>The samples of the last sweep.</summary>
    internal ReadOnlySpan<float> Shown => _shownA;
    internal double Scale => _range;

    private protected override bool Take(float first, float second)
    {
        float a = _channels switch { AudioChannels.Right => second, AudioChannels.Mix => (first + second) / 2, _ => first };
        int slot = (int)(_at % _ringA.Length);
        (_ringA[slot], _ringB[slot]) = (a, second);
        if (_start < 0)
        {
            bool hit = _trigger switch { ScopeTrigger.Rising => _before < _level && a >= _level, ScopeTrigger.Falling => _before > _level && a <= _level, _ => true };
            if (hit && _at > 0 || _at - _free > _rate / 10)
            {
                _start = _at;
                _fraction = hit && _trigger != ScopeTrigger.None && a != _before ? (a - _level) / (a - _before) : 0;
            }
        }
        _before = a;
        _at++;
        // Until all that lies to the right of the trigger is there, and all to the left.
        if (_start < 0 || _at < _start - _lead + _window + 1 || _at < _ringA.Length) return false;
        if (_shownA.Length != _ringA.Length) (_shownA, _shownB) = (new float[_ringA.Length], new float[_ringA.Length]);
        double top = 0;
        for (int n = 0; n < _ringA.Length; n++)
        {
            int from = (int)((_at + n) % _ringA.Length);
            (_shownA[n], _shownB[n]) = (_ringA[from], _ringB[from]);
            top = Math.Max(top, Math.Max(Math.Abs(_ringA[from]), _two ? Math.Abs(_ringB[from]) : 0));
        }
        // Up at once, and down when it is well below: the scale must not jump about.
        if (top > _range || top < _range * 0.3) _range = NiceAbove(top);
        (_shownFraction, _start, _free) = (_fraction, -1, _at);
        return true;
    }

    /// <summary>1, 2 or 5 times a power of ten.</summary>
    private static double NiceAbove(double v)
    {
        if (v < 1e-6) return 1e-6;
        double power = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (double m in new[] { 1.0, 2, 5 }) if (m * power >= v * (1 - 1e-6)) return m * power;
        return 10 * power;
    }

    private double RangeNow => double.IsNaN(Range) ? _range : Range;

    private protected override void DrawGrid(DrawingContext dc, Rect plot, Pen? pen)
    {
        for (int n = 0; n <= 10; n++) GridLine(dc, plot, pen, n / 10.0, true);
        for (int n = 0; n <= 4; n++) GridLine(dc, plot, pen, n / 4.0, false);
    }

    private protected override string? Readout
    {
        get
        {
            double each = TimeSpan / 10;
            return string.Create(CultureInfo.InvariantCulture, $"{(each < 0.5 ? each * 1000 : each):0.##} {(each < 0.5 ? "µs" : "ms")}/div   ±{RangeNow:0.######}");
        }
    }

    private protected override void DrawData(DrawingContext dc, Rect plot, int width, int height)
    {
        if (_shownA.Length == 0) return;
        if (_two) Trace(dc, plot, width, height, _right, _shownB, RightBrush);
        Trace(dc, plot, width, height, _left, _shownA, TraceBrush);
    }

    private void Trace(DrawingContext dc, Rect plot, int width, int height, HeatBitmap bitmap, float[] samples, Brush? brush)
    {
        if (brush is not SolidColorBrush { Color: var color }) return;
        bitmap.Begin(width, height);
        double each = (double)width / (_window - 1), scale = height / 2.0 / RangeNow;
        double Y(float v) => height / 2.0 - v * scale;
        // The first sample kept is the one before the left edge.
        double X(double n) => (n - 1 + _shownFraction) * each;
        // Of many samples in a column, the lowest and the highest will do.
        int group = Math.Max(1, (int)(0.5 / each));
        double x0 = double.NaN, y0 = 0;
        for (int n = 0; n < samples.Length; n += group)
        {
            float low = samples[n], high = low;
            for (int k = n + 1; k < Math.Min(samples.Length, n + group); k++) (low, high) = (Math.Min(low, samples[k]), Math.Max(high, samples[k]));
            double x = X(n);
            To(x, Y(low));
            if (high > low) To(x, Y(high));
        }
        dc.DrawImage(bitmap.End(HeatBitmap.Fade(color), false), plot);

        void To(double x, double y)
        {
            // Twice as much as one pixel holds, or a line between two rows would be half as bright as one on a row.
            if (!double.IsNaN(x0)) bitmap.Line(x0, y0, x, y, 1.6f);
            (x0, y0) = (x, y);
        }
    }
}
