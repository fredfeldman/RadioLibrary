using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>
/// The level of each frequency as a trace, with averaging, maximum and minimum hold, a noise floor, peak labels and a
/// threshold line. Feed it with <see cref="RfDisplay.Push(ReadOnlySpan{float})"/> or <see cref="RfDisplay.Feed"/>.
/// </summary>
public class RfSpectrum : RfDisplay
{
    // ── Trace ──

    public static readonly DependencyProperty TraceStyleProperty = Register<RfSpectrum, TraceStyle>(nameof(TraceStyle), TraceStyle.Filled);
    [Category("Trace")] public TraceStyle TraceStyle { get => Get<TraceStyle>(TraceStyleProperty); set => SetValue(TraceStyleProperty, value); }

    public static readonly DependencyProperty TraceColoringProperty = Register<RfSpectrum, TraceColoring>(nameof(TraceColoring), TraceColoring.Solid);
    [Category("Trace")] public TraceColoring TraceColoring { get => Get<TraceColoring>(TraceColoringProperty); set => SetValue(TraceColoringProperty, value); }

    public static readonly DependencyProperty TraceThicknessProperty = Register<RfSpectrum, double>(nameof(TraceThickness), 1.2, valid: Positive);
    /// <summary>Of the line, or the size of a dot.</summary>
    [Category("Trace")] public double TraceThickness { get => Get<double>(TraceThicknessProperty); set => SetValue(TraceThicknessProperty, value); }

    public static readonly DependencyProperty BarWidthProperty = Register<RfSpectrum, double>(nameof(BarWidth), 5, valid: Positive);
    /// <summary>With <see cref="TraceStyle.Bars"/>, from one bar to the next.</summary>
    [Category("Trace")] public double BarWidth { get => Get<double>(BarWidthProperty); set => SetValue(BarWidthProperty, value); }

    public static readonly DependencyProperty TraceBrushProperty = Register<RfSpectrum, Brush?>(nameof(TraceBrush), Solid(255, 120, 210, 255));
    /// <summary>A gradient or picture works too, but takes far more processor time than one colour.</summary>
    [Category("Trace")] public Brush? TraceBrush { get => Get<Brush?>(TraceBrushProperty); set => SetValue(TraceBrushProperty, value); }

    public static readonly DependencyProperty FillBrushProperty = Register<RfSpectrum, Brush?>(nameof(FillBrush), Solid(56, 40, 160, 255));
    /// <summary>Under the trace, with <see cref="TraceStyle.Filled"/>.</summary>
    [Category("Trace")] public Brush? FillBrush { get => Get<Brush?>(FillBrushProperty); set => SetValue(FillBrushProperty, value); }

    public static readonly DependencyProperty FlattenNoiseProperty = Register<RfSpectrum, bool>(nameof(FlattenNoise), false, changed: d => d.StartNoiseShape());
    /// <summary>
    /// Draws the noise level where the receiver makes it uneven, by moving the trace up and down. This is for the look only:
    /// <see cref="Trace"/>, the noise floor, the readout and the labels of peaks keep the levels as received, so that they can
    /// differ from what the level axis says beside the trace. The threshold belongs to the levels as received too.
    /// </summary>
    [Category("Trace")] public bool FlattenNoise { get => Get<bool>(FlattenNoiseProperty); set => SetValue(FlattenNoiseProperty, value); }

    // ── Averaging and hold ──

    public static readonly DependencyProperty AveragingProperty = Register<RfSpectrum, AveragingMode>(nameof(Averaging), AveragingMode.None, Redraw.No, changed: d => d._average = []);
    [Category("Averaging and hold")] public AveragingMode Averaging { get => Get<AveragingMode>(AveragingProperty); set => SetValue(AveragingProperty, value); }

    public static readonly DependencyProperty AverageCountProperty = Register<RfSpectrum, int>(nameof(AverageCount), 8, Redraw.No, valid: v => v >= 1);
    /// <summary>In spectra. Older ones fade out.</summary>
    [Category("Averaging and hold")] public int AverageCount { get => Get<int>(AverageCountProperty); set => SetValue(AverageCountProperty, value); }

    public static readonly DependencyProperty ShowMaxHoldProperty = Register<RfSpectrum, bool>(nameof(ShowMaxHold), false, changed: d => d._max = []);
    [Category("Averaging and hold")] public bool ShowMaxHold { get => Get<bool>(ShowMaxHoldProperty); set => SetValue(ShowMaxHoldProperty, value); }

    public static readonly DependencyProperty MaxHoldDecayProperty = Register<RfSpectrum, double>(nameof(MaxHoldDecay), 0, Redraw.No, valid: NotNegative);
    /// <summary>In dB per second. 0 holds until <see cref="ClearHold"/>.</summary>
    [Category("Averaging and hold")] public double MaxHoldDecay { get => Get<double>(MaxHoldDecayProperty); set => SetValue(MaxHoldDecayProperty, value); }

    public static readonly DependencyProperty ShowMinHoldProperty = Register<RfSpectrum, bool>(nameof(ShowMinHold), false, changed: d => d._min = []);
    [Category("Averaging and hold")] public bool ShowMinHold { get => Get<bool>(ShowMinHoldProperty); set => SetValue(ShowMinHoldProperty, value); }

    public static readonly DependencyProperty MaxHoldBrushProperty = Register<RfSpectrum, Brush?>(nameof(MaxHoldBrush), Solid(200, 255, 190, 60));
    [Category("Averaging and hold")] public Brush? MaxHoldBrush { get => Get<Brush?>(MaxHoldBrushProperty); set => SetValue(MaxHoldBrushProperty, value); }

    public static readonly DependencyProperty MinHoldBrushProperty = Register<RfSpectrum, Brush?>(nameof(MinHoldBrush), Solid(200, 90, 220, 140));
    [Category("Averaging and hold")] public Brush? MinHoldBrush { get => Get<Brush?>(MinHoldBrushProperty); set => SetValue(MinHoldBrushProperty, value); }

    // ── Level axis ──

    public static readonly DependencyProperty LevelStepProperty = Register<RfSpectrum, double>(nameof(LevelStep), 0, valid: NotNegative);
    /// <summary>In dB between grid lines. 0 fits them to the height, as does a step too small to draw.</summary>
    [Category("Axes")] public double LevelStep { get => Get<double>(LevelStepProperty); set => SetValue(LevelStepProperty, value); }

    // ── Measuring ──

    public static readonly DependencyProperty ShowNoiseFloorProperty = Register<RfSpectrum, bool>(nameof(ShowNoiseFloor), false);
    [Category("Measuring")] public bool ShowNoiseFloor { get => Get<bool>(ShowNoiseFloorProperty); set => SetValue(ShowNoiseFloorProperty, value); }

    public static readonly DependencyProperty NoiseFloorBrushProperty = Register<RfSpectrum, Brush?>(nameof(NoiseFloorBrush), Solid(200, 150, 160, 190));
    [Category("Measuring")] public Brush? NoiseFloorBrush { get => Get<Brush?>(NoiseFloorBrushProperty); set => SetValue(NoiseFloorBrushProperty, value); }

    public static readonly DependencyProperty PeakLabelCountProperty = Register<RfSpectrum, int>(nameof(PeakLabelCount), 0, valid: v => v >= 0);
    /// <summary>How many of the strongest signals in view get a label.</summary>
    [Category("Measuring")] public int PeakLabelCount { get => Get<int>(PeakLabelCountProperty); set => SetValue(PeakLabelCountProperty, value); }

    public static readonly DependencyProperty PeakMinimumProperty = Register<RfSpectrum, double>(nameof(PeakMinimum), 15, valid: Finite);
    /// <summary>In dB above the noise floor, what counts as a signal for a label.</summary>
    [Category("Measuring")] public double PeakMinimum { get => Get<double>(PeakMinimumProperty); set => SetValue(PeakMinimumProperty, value); }

    public static readonly DependencyProperty ThresholdProperty = Register<RfSpectrum, double>(nameof(Threshold), double.NaN, twoWay: true, valid: FiniteOrNaN);
    /// <summary>In dB, a line the user can drag: a squelch, or the trigger of a scanner. NaN draws none.</summary>
    [Category("Measuring")] public double Threshold { get => Get<double>(ThresholdProperty); set => SetValue(ThresholdProperty, value); }

    public static readonly DependencyProperty AllowThresholdDragProperty = Register<RfSpectrum, bool>(nameof(AllowThresholdDrag), true, Redraw.No);
    [Category("Input")] public bool AllowThresholdDrag { get => Get<bool>(AllowThresholdDragProperty); set => SetValue(AllowThresholdDragProperty, value); }

    public static readonly DependencyProperty ThresholdBrushProperty = Register<RfSpectrum, Brush?>(nameof(ThresholdBrush), Solid(230, 240, 80, 100));
    [Category("Measuring")] public Brush? ThresholdBrush { get => Get<Brush?>(ThresholdBrushProperty); set => SetValue(ThresholdBrushProperty, value); }

    private float[] _trace = [], _max = [], _min = [];
    private double[] _average = [];
    private double _start, _binHz;
    private DateTime _time;
    private float[] _columns = [], _maxColumns = [], _minColumns = [];
    private readonly NoiseShape _noise = new();

    // Begins with the trace there is, so that it works for a picture that stands still.
    private void StartNoiseShape()
    {
        _noise.Reset();
        if (FlattenNoise) _noise.Add(_trace, 0);
    }

    /// <summary>In dB, how much lower the trace is drawn at a frequency than it was received.</summary>
    private float Lowered(double hz) => FlattenNoise && _binHz > 0 ? _noise.At((hz - _start) / _binHz) : 0;

    /// <summary>The trace as shown, after averaging: dB per bin. Empty before the first spectrum.</summary>
    public ReadOnlySpan<float> Trace => _trace;
    internal ReadOnlySpan<float> MaxHold => _max;
    internal ReadOnlySpan<float> MinHold => _min;

    /// <summary>Starts maximum and minimum hold again.</summary>
    public void ClearHold()
    {
        _max = [];
        _min = [];
        InvalidateVisual();
    }

    public override void Clear()
    {
        _trace = [];
        _average = [];
        _noise.Reset();
        ClearHold();
        base.Clear();
    }

    protected override void OnFrame(ReadOnlySpan<float> levels, double start, double binHz, DateTime time)
    {
        // Another span or centre: what was averaged and held belongs to other frequencies.
        if (levels.Length != _trace.Length || Math.Abs(start - _start) > binHz / 100 || Math.Abs(binHz - _binHz) > binHz * 1e-9)
        {
            _trace = new float[levels.Length];
            _average = [];
            _max = [];
            _min = [];
        }
        double seconds = Math.Max(0, (time - _time).TotalSeconds);
        (_start, _binHz, _time) = (start, binHz, time);
        Average(levels);
        // By place in the span, not by frequency: tuning does not move the filters of a receiver.
        if (FlattenNoise) _noise.Add(_trace, seconds);

        if (ShowMaxHold)
        {
            float decay = (float)Math.Min(MaxHoldDecay * seconds, 1000);
            if (_max.Length != _trace.Length) _max = [.. _trace];
            else for (int i = 0; i < _max.Length; i++) _max[i] = Math.Max(_max[i] - decay, _trace[i]);
        }
        if (ShowMinHold)
        {
            if (_min.Length != _trace.Length) _min = [.. _trace];
            else for (int i = 0; i < _min.Length; i++) _min[i] = Math.Min(_min[i], _trace[i]);
        }
    }

    // What is seen, so that the line of the noise floor lies on it.
    private protected override ReadOnlySpan<float> FloorSource => _trace;

    private void Average(ReadOnlySpan<float> levels)
    {
        if (Averaging == AveragingMode.None) { levels.CopyTo(_trace); return; }
        bool power = Averaging == AveragingMode.Power, first = _average.Length != levels.Length;
        if (first) _average = new double[levels.Length];
        double weight = first ? 1 : 1.0 / AverageCount;
        for (int i = 0; i < levels.Length; i++)
        {
            double v = power ? Math.Pow(10, levels[i] / 10.0) : levels[i];
            _average[i] += (v - _average[i]) * weight;
            _trace[i] = (float)(power ? 10 * Math.Log10(Math.Max(_average[i], 1e-30)) : _average[i]);
        }
    }

    // ── Drawing ──

    private double YOf(double level, Rect plot) => plot.Top + (ReferenceLevel - level) / LevelRange * plot.Height;

    /// <summary>The level at a vertical position in the control.</summary>
    public double LevelAt(double y)
    {
        var plot = PlotArea;
        return plot.IsEmpty ? double.NaN : ReferenceLevel - (y - plot.Top) / plot.Height * LevelRange;
    }

    protected override void DrawLeftAxis(DrawingContext dc, Rect plot)
    {
        double step = LevelStep, lineHeight = FontSize * 1.33;
        if (step <= 0 || LevelRange / step * 4 > plot.Height) step = SpectrumMath.NiceStep(LevelRange / Math.Max(1, plot.Height / Math.Max(28, lineHeight * 2)));
        int decimals = step < 1 ? (int)Math.Ceiling(-Math.Log10(step) - 1e-9) : 0;
        var pen = ShowGrid ? PenOf(GridBrush) : null;
        var unit = Text(LevelUnit ?? "");
        bool labels = AxisWidth >= 1;
        if (labels) dc.DrawText(unit, new(PlotMargin.Left + 4, plot.Top));

        double bottom = ReferenceLevel - LevelRange;
        for (double k = Math.Ceiling(bottom / step - 1e-9); k * step <= ReferenceLevel + step * 1e-9; k++)
        {
            double level = k * step, y = YOf(level, plot);
            if (pen is not null) HorizontalLine(dc, pen, y, plot);
            if (!labels) continue;
            var text = Text((level == 0 ? 0 : level).ToString("F" + decimals, CultureInfo.InvariantCulture));
            double top = Math.Clamp(y - text.Height / 2, 0, Math.Max(0, plot.Bottom - text.Height));
            // The unit has the corner.
            if (top < plot.Top + unit.Height && plot.Left - 6 - text.Width < PlotMargin.Left + 8 + unit.Width) continue;
            dc.DrawText(text, new(plot.Left - 6 - text.Width, top));
        }
    }

    private double ColumnFrequency(int x) => ViewStart + (x + 0.5) * ViewSpan / _columns.Length;

    private float[] Columns(float[] bins, ref float[] columns, int count)
    {
        if (columns.Length != count) columns = new float[count];
        SpectrumMath.Project(bins, _start, _binHz, ViewStart, ViewSpan, columns, Detector, Interpolate, BinAlignment == BinAlignment.Centered);
        if (FlattenNoise)
            for (int x = 0; x < count; x++) columns[x] -= Lowered(ColumnFrequency(x));
        return columns;
    }

    protected override void DrawData(DrawingContext dc, Rect plot)
    {
        if (_trace.Length > 0)
        {
            double scale = PixelScale;
            int count = Math.Max(1, (int)Math.Round(plot.Width * scale));
            Columns(_trace, ref _columns, count);
            if (ShowMinHold && _min.Length > 0) Columns(_min, ref _minColumns, count);
            if (ShowMaxHold && _max.Length > 0) Columns(_max, ref _maxColumns, count);
            if (!DrawBitmap(dc, plot, scale)) DrawGeometry(dc, plot, scale);
            if (PeakLabelCount > 0) DrawPeaks(dc, plot, scale);
        }

        if (ShowNoiseFloor && !double.IsNaN(NoiseFloor))
            DrawLevelLine(dc, plot, NoiseFloor, PenOf(NoiseFloorBrush, 1, DashStyles.Dash), $"Noise {Level(NoiseFloor)}", NoiseFloorBrush);
        if (!double.IsNaN(Threshold))
            DrawLevelLine(dc, plot, Threshold, PenOf(ThresholdBrush, 1.2), Level(Threshold), ThresholdBrush);
    }

    private readonly TraceBitmap _bitmap = new();
    private float[] _ys = [];

    /// <summary>Draws the traces the fast way. False if a brush is not of one colour, or for bars, which WPF draws well.</summary>
    private bool DrawBitmap(DrawingContext dc, Rect plot, double scale)
    {
        bool byLevel = TraceColoring == TraceColoring.Level;
        if (TraceStyle == TraceStyle.Bars) return false;
        Color line = default, fill = default, min = default, max = default;
        if (!byLevel && !(Single(TraceBrush, out line) && Single(FillBrush, out fill))) return false;
        if (!Single(MinHoldBrush, out min) || !Single(MaxHoldBrush, out max)) return false;

        int height = Math.Max(1, (int)Math.Round(plot.Height * scale));
        _bitmap.Begin(_columns.Length, height);
        var colors = new Color[height];
        void Use(Color color, byte alpha)
        {
            if (!byLevel) { Array.Fill(colors, color); return; }
            for (int y = 0; y < height; y++)
            {
                var c = LevelColor(1 - (y + 0.5) / height);
                colors[y] = Color.FromArgb(alpha, c.R, c.G, c.B);
            }
        }

        var ys = Rows(_columns, height);
        if (TraceStyle == TraceStyle.Filled)
        {
            Use(fill, 90);
            _bitmap.Fill(ys, colors);
        }
        Use(line, 255);
        _bitmap.Stroke(ys, colors, (float)(TraceThickness * scale), TraceStyle != TraceStyle.Dots);
        if (ShowMinHold && _min.Length > 0)
        {
            Array.Fill(colors, min);
            _bitmap.Stroke(Rows(_minColumns, height), colors, (float)scale, true);
        }
        if (ShowMaxHold && _max.Length > 0)
        {
            Array.Fill(colors, max);
            _bitmap.Stroke(Rows(_maxColumns, height), colors, (float)scale, true);
        }
        dc.DrawImage(_bitmap.End(), plot);
        return true;
    }

    /// <summary>Levels as pixels from the top of the plot; NaN where there is none.</summary>
    private ReadOnlySpan<float> Rows(float[] columns, int height)
    {
        if (_ys.Length != columns.Length) _ys = new float[columns.Length];
        float top = (float)ReferenceLevel, scale = (float)(height / LevelRange);
        for (int x = 0; x < columns.Length; x++)
            _ys[x] = float.IsNegativeInfinity(columns[x]) ? float.NaN : Math.Clamp((top - columns[x]) * scale, -100, height + 100);
        return _ys;
    }

    private static bool Single(Brush? brush, out Color color)
    {
        color = Colors.Transparent;
        if (brush is null) return true;
        if (brush is not SolidColorBrush solid) return false;
        color = Color.FromArgb((byte)Math.Round(solid.Color.A * Math.Clamp(solid.Opacity, 0, 1)), solid.Color.R, solid.Color.G, solid.Color.B);
        return true;
    }

    private void DrawGeometry(DrawingContext dc, Rect plot, double scale)
    {
        Brush? line = TraceBrush, fill = FillBrush;
        if (TraceColoring == TraceColoring.Level) (line, fill) = (LevelBrush(plot, 1), LevelBrush(plot, 0.35));
        switch (TraceStyle)
        {
            case TraceStyle.Bars:
                dc.DrawGeometry(line, null, Bars(plot, scale));
                break;
            case TraceStyle.Dots:
                dc.DrawGeometry(line, null, Dots(plot, scale));
                break;
            default:
                if (TraceStyle == TraceStyle.Filled) dc.DrawGeometry(fill, null, Curve(_columns, plot, scale, true));
                dc.DrawGeometry(null, PenOf(line, TraceThickness), Curve(_columns, plot, scale, false));
                break;
        }
        if (ShowMinHold && _min.Length > 0) dc.DrawGeometry(null, PenOf(MinHoldBrush), Curve(_minColumns, plot, scale, false));
        if (ShowMaxHold && _max.Length > 0) dc.DrawGeometry(null, PenOf(MaxHoldBrush), Curve(_maxColumns, plot, scale, false));
    }

    /// <summary>Starts above the darkest colours of the palette, in which a trace could not be seen.</summary>
    private Color LevelColor(double position) => Palette.ColorAt(0.25 + 0.75 * position);

    private string Level(double level) => level.ToString("0.0", CultureInfo.InvariantCulture) + " " + LevelUnit;

    private void DrawLevelLine(DrawingContext dc, Rect plot, double level, Pen? pen, string label, Brush? brush)
    {
        double y = YOf(level, plot);
        if (y < plot.Top || y > plot.Bottom) return;
        HorizontalLine(dc, pen, y, plot);
        var text = Text(label, brush);
        dc.DrawText(text, new(plot.Right - text.Width - 4, y - text.Height - 1 < plot.Top ? y + 1 : y - text.Height - 1));
    }

    private LinearGradientBrush LevelBrush(Rect plot, double opacity)
    {
        var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new(0, plot.Bottom), EndPoint = new(0, plot.Top), Opacity = opacity };
        for (int i = 0; i <= 16; i++) brush.GradientStops.Add(new(LevelColor(i / 16.0), i / 16.0));
        brush.Freeze();
        return brush;
    }

    private double ColumnY(float level, Rect plot) => Math.Clamp(YOf(level, plot), plot.Top - 4, plot.Bottom + 4);

    private StreamGeometry Curve(float[] columns, Rect plot, double scale, bool closed)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            double X(int x) => plot.Left + (x + 0.5) / scale;
            for (int x = 0; x < columns.Length; x++)
            {
                if (float.IsNegativeInfinity(columns[x])) continue;
                int first = x;
                if (closed)
                {
                    g.BeginFigure(new(X(x), plot.Bottom + 4), true, true);
                    g.LineTo(new(X(x), ColumnY(columns[x], plot)), false, false);
                }
                else g.BeginFigure(new(X(x), ColumnY(columns[x], plot)), false, false);
                while (x + 1 < columns.Length && !float.IsNegativeInfinity(columns[x + 1])) g.LineTo(new(X(++x), ColumnY(columns[x], plot)), !closed, false);
                if (closed) g.LineTo(new(X(x), plot.Bottom + 4), false, false);
                else if (x == first) g.LineTo(new(X(x) + 1 / scale, ColumnY(columns[x], plot)), true, false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static void Box(StreamGeometryContext g, double left, double top, double right, double bottom)
    {
        g.BeginFigure(new(left, top), true, true);
        g.LineTo(new(right, top), false, false);
        g.LineTo(new(right, bottom), false, false);
        g.LineTo(new(left, bottom), false, false);
    }

    private StreamGeometry Bars(Rect plot, double scale)
    {
        var geometry = new StreamGeometry();
        int width = Math.Max(2, (int)Math.Round(BarWidth * scale));
        using (var g = geometry.Open())
        {
            for (int x = 0; x < _columns.Length; x += width)
            {
                float level = SpectrumMath.Reduce(_columns.AsSpan(x, Math.Min(width, _columns.Length - x)), Detector);
                if (float.IsNegativeInfinity(level)) continue;
                double y = ColumnY(level, plot);
                if (y < plot.Bottom) Box(g, plot.Left + x / scale, y, Math.Min(plot.Right, plot.Left + (x + width - 1) / scale), plot.Bottom);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private StreamGeometry Dots(Rect plot, double scale)
    {
        var geometry = new StreamGeometry();
        double r = TraceThickness / 2;
        using (var g = geometry.Open())
        {
            for (int x = 0; x < _columns.Length; x++)
            {
                if (float.IsNegativeInfinity(_columns[x])) continue;
                double cx = plot.Left + (x + 0.5) / scale, cy = ColumnY(_columns[x], plot);
                Box(g, cx - r, cy - r, cx + r, cy + r);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>The strongest signals in view, strongest first: frequency and level of their highest bin.</summary>
    internal List<(double Hz, float Level)> FindPeaks(int count, double apartHz)
    {
        var peaks = new List<(double Hz, float Level)>();
        if (_trace.Length < 3 || double.IsNaN(NoiseFloor)) return peaks;
        double least = NoiseFloor + PeakMinimum;
        int from = Math.Max(1, (int)Math.Ceiling((ViewStart - _start) / _binHz - 0.5));
        int to = Math.Min(_trace.Length - 2, (int)Math.Floor((ViewStart + ViewSpan - _start) / _binHz - 0.5));
        var tops = new List<int>();
        for (int i = from; i <= to; i++)
            if (_trace[i] >= least && _trace[i] >= _trace[i - 1] && _trace[i] > _trace[i + 1]) tops.Add(i);
        foreach (int i in tops.OrderByDescending(i => _trace[i]))
        {
            double hz = _start + (i + 0.5) * _binHz;
            if (peaks.Any(p => Math.Abs(p.Hz - hz) < apartHz)) continue;
            peaks.Add((hz, _trace[i]));
            if (peaks.Count == count) break;
        }
        return peaks;
    }

    private void DrawPeaks(DrawingContext dc, Rect plot, double scale)
    {
        var used = new List<Rect>();
        foreach (var (hz, level) in FindPeaks(PeakLabelCount, 24 * ViewSpan / plot.Width))
        {
            double x = PositionOf(hz), y = ColumnY(level - Lowered(hz), plot);
            var text = Text($"{FormatFrequency(hz)}\n{Level(level)}");
            text.TextAlignment = TextAlignment.Center;
            double w = text.Width, left = Math.Clamp(x - w / 2, plot.Left + 2, Math.Max(plot.Left + 2, plot.Right - w - 2));
            var box = new Rect(left, Math.Max(plot.Top + 2, y - text.Height - 8), w, text.Height);
            if (used.Any(u => u.IntersectsWith(box))) continue;
            used.Add(box);
            dc.DrawRoundedRectangle(ReadoutBackground, null, Rect.Inflate(box, 3, 1), 3, 3);
            // With centred alignment, the origin is the middle of the text.
            dc.DrawText(text, new(left + w / 2, box.Top));
            if (y - 6 > box.Bottom) dc.DrawLine(PenOf(TextBrush), new(x, box.Bottom + 1), new(x, y - 1));
        }
    }

    protected override string CursorDetail(Point mouse, Rect plot)
    {
        int column = (int)((mouse.X - plot.Left) * PixelScale);
        string trace = _trace.Length > 0 && column >= 0 && column < _columns.Length && !float.IsNegativeInfinity(_columns[column]) ? Level(_columns[column] + Lowered(ColumnFrequency(column))) : "";
        return trace;
    }

    // ── Input ──

    private bool _dragThreshold;
    private double _dragY, _dragReference;

    private bool OverThreshold(Point p, Rect plot) =>
        AllowThresholdDrag && !double.IsNaN(Threshold) && plot.Contains(p) && Math.Abs(p.Y - YOf(Threshold, plot)) <= 4;

    private protected override Cursor? OwnCursor(Point p, Rect plot) => OverThreshold(p, plot) || OverLeftAxis(p, plot) ? Cursors.SizeNS : null;

    private protected override bool BeginOwnDrag(Point p, Rect plot)
    {
        _dragThreshold = OverThreshold(p, plot);
        (_dragY, _dragReference) = (p.Y, ReferenceLevel);
        return _dragThreshold || OverLeftAxis(p, plot);
    }

    private protected override void ContinueOwnDrag(Point p, Rect plot)
    {
        if (_dragThreshold) SetCurrentValue(ThresholdProperty, Math.Clamp(LevelAt(p.Y), ReferenceLevel - LevelRange, ReferenceLevel));
        else SetCurrentValue(ReferenceLevelProperty, Math.Round(_dragReference + (p.Y - _dragY) / plot.Height * LevelRange));
    }

    private protected override void WheelAxis(double notches, Point p, bool control) =>
        SetCurrentValue(LevelRangeProperty, Math.Clamp(Math.Round(LevelRange - notches * 5), 10, 300));
}
