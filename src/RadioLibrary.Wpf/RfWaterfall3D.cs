using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioLibrary;

public enum SurfaceStyle
{
    /// <summary>A closed surface, coloured by level.</summary>
    Surface,
    /// <summary>One coloured line per spectrum, each hiding what is behind it.</summary>
    Lines,
    /// <summary>The surface, with the lines darker on it.</summary>
    SurfaceAndLines,
    /// <summary>A bar for each band of an audio spectrum. RF has no bands: there, upright walls.</summary>
    Bars,
}

/// <summary>
/// Spectra as a landscape: frequency to the right, level upwards, and the past into the distance. The newest spectrum
/// is at the front, on the frequency axis.
/// </summary>
public class RfWaterfall3D : RfHistoryDisplay
{
    public static readonly DependencyProperty SurfaceStyleProperty = Register<RfWaterfall3D, SurfaceStyle>(nameof(SurfaceStyle), SurfaceStyle.Surface);
    [Category("Surface")] public SurfaceStyle SurfaceStyle { get => Get<SurfaceStyle>(SurfaceStyleProperty); set => SetValue(SurfaceStyleProperty, value); }

    public static readonly DependencyProperty LineThicknessProperty = Register<RfWaterfall3D, double>(nameof(LineThickness), 1.3, valid: Positive);
    [Category("Surface")] public double LineThickness { get => Get<double>(LineThicknessProperty); set => SetValue(LineThicknessProperty, value); }

    public static readonly DependencyProperty GammaProperty = Register<RfWaterfall3D, double>(nameof(Gamma), 1, valid: v => v is >= 0.1 and <= 10);
    /// <summary>Above 1 darkens weak signals, below 1 lifts them.</summary>
    [Category("Surface")] public double Gamma { get => Get<double>(GammaProperty); set => SetValue(GammaProperty, value); }

    public static readonly DependencyProperty InvertPaletteProperty = Register<RfWaterfall3D, bool>(nameof(InvertPalette), false);
    [Category("Surface")] public bool InvertPalette { get => Get<bool>(InvertPaletteProperty); set => SetValue(InvertPaletteProperty, value); }

    public static readonly DependencyProperty FadeProperty = Register<RfWaterfall3D, double>(nameof(Fade), 0.35, valid: v => v is >= 0 and <= 1);
    /// <summary>How far the most distant spectrum goes into <see cref="FadeColor"/>, from 0 to 1.</summary>
    [Category("Surface")] public double Fade { get => Get<double>(FadeProperty); set => SetValue(FadeProperty, value); }

    public static readonly DependencyProperty FadeColorProperty = Register<RfWaterfall3D, Color>(nameof(FadeColor), Color.FromRgb(8, 10, 18));
    /// <summary>Also the body under the lines, with <see cref="SurfaceStyle.Lines"/>.</summary>
    [Category("Surface")] public Color FadeColor { get => Get<Color>(FadeColorProperty); set => SetValue(FadeColorProperty, value); }

    public static readonly DependencyProperty DepthLinesProperty = Register<RfWaterfall3D, int>(nameof(DepthLines), 120, valid: v => v is >= 2 and <= 2000);
    /// <summary>How many spectra from front to back.</summary>
    [Category("Waterfall")] public int DepthLines { get => Get<int>(DepthLinesProperty); set => SetValue(DepthLinesProperty, value); }

    public static readonly DependencyProperty ShowTimesProperty = Register<RfWaterfall3D, bool>(nameof(ShowTimes), true);
    /// <summary>Writes ages along the left edge of the floor.</summary>
    [Category("Axes")] public bool ShowTimes { get => Get<bool>(ShowTimesProperty); set => SetValue(ShowTimesProperty, value); }

    private static object CoerceTilt(DependencyObject d, object value) => Math.Clamp((double)value, 0.05, 0.95);
    private static object CoerceSkew(DependencyObject d, object value) => Math.Clamp((double)value, -1, 1);

    public static readonly DependencyProperty TiltProperty = Register<RfWaterfall3D, double>(nameof(Tilt), 0.55, twoWay: true, valid: Finite, coerce: CoerceTilt);
    /// <summary>The part of the height that the floor takes, from 0.05 to 0.95: small looks along it, large looks down on it.</summary>
    [Category("Camera")] public double Tilt { get => Get<double>(TiltProperty); set => SetValue(TiltProperty, value); }

    public static readonly DependencyProperty SkewProperty = Register<RfWaterfall3D, double>(nameof(Skew), 0, twoWay: true, valid: Finite, coerce: CoerceSkew);
    /// <summary>Where the past goes: -1 to the left edge, 0 to the middle, 1 to the right edge.</summary>
    [Category("Camera")] public double Skew { get => Get<double>(SkewProperty); set => SetValue(SkewProperty, value); }

    public static readonly DependencyProperty BackWidthProperty = Register<RfWaterfall3D, double>(nameof(BackWidth), 0.6, valid: v => v is >= 0.1 and <= 1);
    /// <summary>The width of the far edge against the near one. 1 has no perspective.</summary>
    [Category("Camera")] public double BackWidth { get => Get<double>(BackWidthProperty); set => SetValue(BackWidthProperty, value); }

    public static readonly DependencyProperty AllowRotateProperty = Register<RfWaterfall3D, bool>(nameof(AllowRotate), true, Redraw.No);
    /// <summary>Lets the user change <see cref="Tilt"/> and <see cref="Skew"/> by dragging with the right button.</summary>
    [Category("Input")] public bool AllowRotate { get => Get<bool>(AllowRotateProperty); set => SetValue(AllowRotateProperty, value); }

    private readonly Landscape _landscape = new();
    private readonly Room _room = new();

    private protected override int LinesPerRow => Math.Max(1, (int)Math.Round(1 / TimeZoom));
    private protected override int RowsInView => TimeZoom > 1 ? Math.Max(2, (int)Math.Round(DepthLines / TimeZoom)) : DepthLines;
    private protected override double ZoomFor(int lines) => (double)DepthLines / Math.Max(2, lines);

    /// <summary>How many rows there are to draw.</summary>
    private int Shown => LineCount == 0 ? 0 : Math.Min(RowsInView, RowOf(LineCount - 1) + 1);

    /// <summary>The newest line of a row, counted from the front.</summary>
    private WaterfallLine? ShownAt(int row) => row < 0 || row >= Shown ? null : LineAt(AgesOf(row).Newest);

    private Camera View => new(Tilt, Skew, BackWidth, RowsInView);

    // ── Drawing ──

    protected override void DrawData(DrawingContext dc, Rect plot)
    {
        if (LineCount == 0) return;
        var look = new LandscapeLook(SurfaceStyle, Palette.ToPixels(Gamma, InvertPalette), FadeColor, Fade, LineThickness, ReferenceLevel - LevelRange, LevelRange);
        _landscape.Draw(dc, plot, PixelScale, View, look, Shown, (row, columns) => ProjectRow(AgesOf(row), CurrentProjection(columns.Length), columns, _room));
    }

    /// <summary>A frequency runs along the floor into the distance.</summary>
    private protected override void FrequencyLine(DrawingContext dc, Pen? pen, double x, Rect plot)
    {
        double part = (x - plot.Left) / plot.Width;
        if (part is < 0 or > 1) return;
        // Straight, whatever the perspective.
        dc.DrawLine(pen, View.Floor(part, 0, plot), View.Floor(part, RowsInView - 1, plot));
    }

    private protected override void FrequencyArea(DrawingContext dc, Brush? brush, double x0, double x1, Rect plot) =>
        dc.DrawGeometry(brush, null, View.Strip((x0 - plot.Left) / plot.Width, (x1 - plot.Left) / plot.Width, plot));

    protected override void DrawLeftAxis(DrawingContext dc, Rect plot)
    {
        if (ShowGrid) View.DrawGrid(dc, PenOf(GridBrush), plot);
        if (AxisWidth < 1) return;

        // The levels stand at the front edge.
        double ridge = View.RidgeHeight(plot), step = SpectrumMath.NiceStep(LevelRange / Math.Max(1, ridge / Math.Max(24, FontSize * 2.2)));
        double zero = LevelZero, top = ReferenceLevel - zero;
        for (double k = Math.Ceiling((top - LevelRange) / step - 1e-9); k * step <= top + step * 1e-9; k++)
        {
            double y = plot.Bottom - (k * step - top + LevelRange) / LevelRange * ridge;
            if (y < plot.Top) break;
            var text = Text((k == 0 ? 0 : k * step).ToString("0.##", CultureInfo.InvariantCulture));
            dc.DrawText(text, new(plot.Left - 8 - text.Width, Math.Clamp(y - text.Height / 2, plot.Top, plot.Bottom - text.Height)));
            dc.DrawLine(PenOf(TextBrush), new(plot.Left - 5, Snap(y)), new(plot.Left - 1, Snap(y)));
        }
    }

    private protected override void DrawOver(DrawingContext dc, Rect plot)
    {
        base.DrawOver(dc, plot);
        if (!ShowTimes || LineCount < 2) return;
        double last = double.PositiveInfinity;
        var newest = LineAt(0)!.Time;
        foreach (double part in new[] { 0.25, 0.5, 0.75, 1 })
        {
            int age = (int)Math.Round(View.AgeAt(part));
            if (ShownAt(age) is not { } line) break;
            double seconds = (newest - line.Time).TotalSeconds;
            var text = Text("-" + seconds.ToString(seconds < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " s");
            var at = View.Floor(0, age, plot);
            double top = Math.Max(plot.Top, at.Y - text.Height / 2);
            if (top + text.Height > last) continue;
            last = top;
            double left = Math.Max(plot.Left + 2, at.X - text.Width - 6);
            dc.DrawRoundedRectangle(ReadoutBackground, null, new(left - 2, top, text.Width + 4, text.Height), 2, 2);
            dc.DrawText(text, new(left, top));
        }
    }

    // ── Input ──

    /// <summary>The age of the line at a place, and the frequency there.</summary>
    internal (int Age, double Frequency) Pick(Point p)
    {
        var plot = PlotArea;
        var (age, part) = _landscape.Pick(p, plot, PixelScale, View);
        return (age, ViewStart + part * ViewSpan);
    }

    private protected override double FrequencyUnder(Point p) => Pick(p).Frequency;

    protected override string CursorDetail(Point mouse, Rect plot)
    {
        var (age, frequency) = Pick(mouse);
        if (age < 0 || age >= Shown || LineOf(age, frequency) is not { } line) return "";
        double seconds = (LineAt(0)!.Time - line.Time).TotalSeconds;
        string level = LevelText(line, frequency);
        return (level.Length > 0 ? level + "\n" : "") + "-" + seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }

    private Point? _turnFrom;
    private double _turnTilt, _turnSkew, _levelY, _levelReference;

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Right || !AllowRotate || PlotArea.IsEmpty) return;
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
        if (e.ChangedButton == MouseButton.Right && _turnFrom is not null) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _turnFrom = null;
    }

    private protected override Cursor? OwnCursor(Point p, Rect plot) => OverLeftAxis(p, plot) ? Cursors.SizeNS : null;

    private protected override bool BeginOwnDrag(Point p, Rect plot)
    {
        (_levelY, _levelReference) = (p.Y, ReferenceLevel);
        return OverLeftAxis(p, plot);
    }

    private protected override void ContinueOwnDrag(Point p, Rect plot) =>
        SetCurrentValue(ReferenceLevelProperty, Math.Round(_levelReference + (p.Y - _levelY) / View.RidgeHeight(plot) * LevelRange));

    private protected override void WheelAxis(double notches, Point p, bool control)
    {
        if (control) ZoomTime(Math.Pow(1.25, notches), 0);
        else SetCurrentValue(LevelRangeProperty, Math.Clamp(Math.Round(LevelRange - notches * 5), 10, 300));
    }
}
