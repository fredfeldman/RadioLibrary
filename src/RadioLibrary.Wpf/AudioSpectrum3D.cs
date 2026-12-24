using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>
/// The spectrum of sound as a landscape: frequency to the right, level upwards, and the past into the distance.
/// Bands, weighting, attack and release work as in <see cref="AudioSpectrum"/>.
/// </summary>
public class AudioSpectrum3D : AudioDisplay
{
    private static DependencyProperty Register<T>(string name, T value, Change change = Change.Drawing, Predicate<T>? valid = null, bool twoWay = false,
        CoerceValueCallback? coerce = null) => Register<AudioSpectrum3D, T>(name, value, change, valid, twoWay, coerce);

    public static readonly DependencyProperty SurfaceStyleProperty = Register(nameof(SurfaceStyle), SurfaceStyle.Surface, Change.Analysis);
    [Category("Surface")] public SurfaceStyle SurfaceStyle { get => Get<SurfaceStyle>(SurfaceStyleProperty); set => SetValue(SurfaceStyleProperty, value); }

    public static readonly DependencyProperty BarGapProperty = Register(nameof(BarGap), 0.25, valid: v => v is >= 0 and <= 0.9);
    /// <summary>With <see cref="SurfaceStyle.Bars"/>, the part of a band that stays empty.</summary>
    [Category("Surface")] public double BarGap { get => Get<double>(BarGapProperty); set => SetValue(BarGapProperty, value); }

    public static readonly DependencyProperty LineThicknessProperty = Register(nameof(LineThickness), 1.3, valid: RfDisplay.Positive);
    [Category("Surface")] public double LineThickness { get => Get<double>(LineThicknessProperty); set => SetValue(LineThicknessProperty, value); }

    public static readonly DependencyProperty GammaProperty = Register(nameof(Gamma), 1.0, valid: v => v is >= 0.1 and <= 10);
    /// <summary>Above 1 darkens weak levels, below 1 lifts them.</summary>
    [Category("Surface")] public double Gamma { get => Get<double>(GammaProperty); set => SetValue(GammaProperty, value); }

    public static readonly DependencyProperty FadeProperty = Register(nameof(Fade), 0.35, valid: v => v is >= 0 and <= 1);
    /// <summary>How far the most distant spectrum goes into <see cref="FadeColor"/>, from 0 to 1.</summary>
    [Category("Surface")] public double Fade { get => Get<double>(FadeProperty); set => SetValue(FadeProperty, value); }

    public static readonly DependencyProperty FadeColorProperty = Register(nameof(FadeColor), Color.FromRgb(8, 10, 18));
    [Category("Surface")] public Color FadeColor { get => Get<Color>(FadeColorProperty); set => SetValue(FadeColorProperty, value); }

    public static readonly DependencyProperty DepthLinesProperty = Register(nameof(DepthLines), 90, Change.Analysis, v => v is >= 2 and <= 2000);
    /// <summary>How many spectra from front to back.</summary>
    [Category("Movement")] public int DepthLines { get => Get<int>(DepthLinesProperty); set => SetValue(DepthLinesProperty, value); }

    public static readonly DependencyProperty LinesPerSecondProperty = Register(nameof(LinesPerSecond), 0.0, Change.None, RfDisplay.NotNegative);
    /// <summary>The speed. 0 makes a line of every spectrum; otherwise a line keeps the peaks of its spectra.</summary>
    [Category("Movement")] public double LinesPerSecond { get => Get<double>(LinesPerSecondProperty); set => SetValue(LinesPerSecondProperty, value); }

    public static readonly DependencyProperty ShowTimesProperty = Register(nameof(ShowTimes), true);
    /// <summary>Writes ages along the left edge of the floor.</summary>
    [Category("Axes")] public bool ShowTimes { get => Get<bool>(ShowTimesProperty); set => SetValue(ShowTimesProperty, value); }

    public static readonly DependencyProperty TiltProperty = Register(nameof(Tilt), 0.55, valid: RfDisplay.Finite, twoWay: true, coerce: (_, v) => Math.Clamp((double)v, 0.05, 0.95));
    /// <summary>The part of the height that the floor takes, from 0.05 to 0.95.</summary>
    [Category("Camera")] public double Tilt { get => Get<double>(TiltProperty); set => SetValue(TiltProperty, value); }

    public static readonly DependencyProperty SkewProperty = Register(nameof(Skew), 0.0, valid: RfDisplay.Finite, twoWay: true, coerce: (_, v) => Math.Clamp((double)v, -1, 1));
    /// <summary>Where the past goes: -1 to the left edge, 0 to the middle, 1 to the right edge.</summary>
    [Category("Camera")] public double Skew { get => Get<double>(SkewProperty); set => SetValue(SkewProperty, value); }

    public static readonly DependencyProperty BackWidthProperty = Register(nameof(BackWidth), 0.6, valid: v => v is >= 0.1 and <= 1);
    /// <summary>The width of the far edge against the near one. 1 has no perspective.</summary>
    [Category("Camera")] public double BackWidth { get => Get<double>(BackWidthProperty); set => SetValue(BackWidthProperty, value); }

    public static readonly DependencyProperty AllowRotateProperty = Register(nameof(AllowRotate), true, Change.None);
    /// <summary>Lets the user change <see cref="Tilt"/> and <see cref="Skew"/> by dragging with either button.</summary>
    [Category("Camera")] public bool AllowRotate { get => Get<bool>(AllowRotateProperty); set => SetValue(AllowRotateProperty, value); }

    private readonly Landscape _landscape = new();
    private readonly LineJoiner _joiner = new();
    private (float[] Levels, DateTime Time)[] _lines = [];
    private int _newest = -1, _count;
    // Of sound, not of the clock.
    private DateTime _time = DateTime.UnixEpoch;

    public int LineCount => _count;

    private (float[] Levels, DateTime Time) LineAt(int age) => _lines[(_newest - age + _lines.Length) % _lines.Length];

    private Camera View => new(Tilt, Skew, BackWidth, DepthLines);

    // One surface cannot show two channels.
    private protected override bool ShowsBoth => false;
    private protected override bool WantsBins => SurfaceStyle != SurfaceStyle.Bars;

    private protected override void OnReset()
    {
        // The old lines have other bands.
        _lines = new (float[], DateTime)[DepthLines];
        (_newest, _count) = (-1, 0);
        _joiner.Reset();
    }

    private protected override void OnLevels(double seconds)
    {
        _time = _time.AddSeconds(seconds);
        if (!_joiner.Add(LevelsOf(0), 0, 1, _time, LinesPerSecond, Detector.Peak, out var line)) return;
        _newest = (_newest + 1) % _lines.Length;
        _count = Math.Min(_count + 1, _lines.Length);
        var levels = _lines[_newest].Levels;
        if (levels is null || levels.Length != line.Length) levels = new float[line.Length];
        line.CopyTo(levels);
        _lines[_newest] = (levels, _time);
    }

    private protected override void DrawData(DrawingContext dc, Rect plot)
    {
        if (_count == 0) return;
        var look = new LandscapeLook(SurfaceStyle, Palette.ToPixels(Gamma, false), FadeColor, Fade, LineThickness, ReferenceLevel - LevelRange, LevelRange);
        _landscape.Draw(dc, plot, PixelScale, View, look, _count, (age, columns) =>
        {
            if (SurfaceStyle == SurfaceStyle.Bars) BarsOf(LineAt(age).Levels, columns, BarGap);
            else LevelLine(LineAt(age).Levels, columns);
        });
    }

    /// <summary>The level of its band in each column, and nothing in the gaps.</summary>
    private void BarsOf(float[] levels, Span<float> columns, double gap)
    {
        columns.Fill(float.NegativeInfinity);
        for (int b = 0; b < levels.Length; b++)
        {
            double left = PartOf(BandEdges[b].Low) * columns.Length, right = PartOf(BandEdges[b].High) * columns.Length;
            int from = Math.Clamp((int)Math.Round(left), 0, columns.Length - 1);
            int to = Math.Clamp((int)Math.Round(right - (right - left) * gap), from + 1, columns.Length);
            columns[from..to].Fill(levels[b]);
        }
    }

    // ── Drawing around it ──

    private protected override void FrequencyLine(DrawingContext dc, Pen? pen, double x, Rect plot)
    {
        double part = (x - plot.Left) / plot.Width;
        if (part is >= 0 and <= 1) dc.DrawLine(pen, View.Floor(part, 0, plot), View.Floor(part, DepthLines - 1, plot));
    }

    private protected override void FrequencyArea(DrawingContext dc, Brush? brush, double x0, double x1, Rect plot) =>
        dc.DrawGeometry(brush, null, View.Strip((x0 - plot.Left) / plot.Width, (x1 - plot.Left) / plot.Width, plot));

    private protected override double LevelHeight(Rect plot) => View.RidgeHeight(plot);

    private protected override void DrawLevelGrid(DrawingContext dc, Rect plot) => View.DrawGrid(dc, PenOf(GridBrush), plot);

    private protected override void DrawOver(DrawingContext dc, Rect plot)
    {
        if (!ShowTimes || _count < 2) return;
        double last = double.PositiveInfinity;
        foreach (double rise in new[] { 0.25, 0.5, 0.75, 1 })
        {
            int age = (int)Math.Round(View.AgeAt(rise));
            if (age >= _count) break;
            var text = Text("-" + (LineAt(0).Time - LineAt(age).Time).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            var at = View.Floor(0, age, plot);
            double top = Math.Max(plot.Top, at.Y - text.Height / 2), left = Math.Max(plot.Left + 2, at.X - text.Width - 6);
            if (top + text.Height > last) continue;
            last = top;
            dc.DrawRoundedRectangle(ReadoutBackground, null, new(left - 2, top, text.Width + 4, text.Height), 2, 2);
            dc.DrawText(text, new(left, top));
        }
    }

    // ── Input ──

    internal (int Age, double Frequency) Pick(Point p)
    {
        var plot = PlotArea;
        var (age, part) = _landscape.Pick(p, plot, PixelScale, View);
        return (age, FrequencyAt(plot.Left + part * plot.Width));
    }

    private protected override double FrequencyUnder(Point p) => Pick(p).Frequency;

    private protected override IEnumerable<string> CursorDetails(Point p, double frequency)
    {
        int age = Pick(p).Age;
        if (age >= _count) yield break;
        if (LevelIn(LineAt(age).Levels, frequency) is { } level) yield return level;
        yield return "-" + (LineAt(0).Time - LineAt(age).Time).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }

    private Point? _turnFrom;
    private double _turnTilt, _turnSkew;

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Handled || !AllowRotate || PlotArea.IsEmpty) return;
        BeginTurn(e.GetPosition(this));
        CaptureMouse();
    }

    internal void BeginTurn(Point p) => (_turnFrom, _turnTilt, _turnSkew) = (p, Tilt, Skew);

    internal void Turn(Point p)
    {
        if (_turnFrom is not { } from || PlotArea.IsEmpty) return;
        SetCurrentValue(SkewProperty, Math.Clamp(_turnSkew + (p.X - from.X) / PlotArea.Width * 2, -1, 1));
        SetCurrentValue(TiltProperty, Math.Clamp(_turnTilt - (p.Y - from.Y) / PlotArea.Height, 0.05, 0.95));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Turn(e.GetPosition(this));
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_turnFrom is not null) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _turnFrom = null;
    }
}
