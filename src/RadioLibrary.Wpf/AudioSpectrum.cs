using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>The spectrum of sound, as bars, blocks or a line.</summary>
public class AudioSpectrum : AudioDisplay
{
    private static DependencyProperty Register<T>(string name, T value, Change change = Change.Drawing, Predicate<T>? valid = null) =>
        Register<AudioSpectrum, T>(name, value, change, valid);

    public static readonly DependencyProperty ShowPeaksProperty = Register(nameof(ShowPeaks), true);
    /// <summary>Marks the highest level of late: a cap on each bar, or a second line.</summary>
    [Category("Movement")] public bool ShowPeaks { get => Get<bool>(ShowPeaksProperty); set => SetValue(ShowPeaksProperty, value); }

    public static readonly DependencyProperty PeakHoldTimeProperty = Register(nameof(PeakHoldTime), 1000.0, Change.None, v => v >= 0);
    /// <summary>In milliseconds, before a peak falls. Infinity holds it until <see cref="ClearPeaks"/>.</summary>
    [Category("Movement")] public double PeakHoldTime { get => Get<double>(PeakHoldTimeProperty); set => SetValue(PeakHoldTimeProperty, value); }

    public static readonly DependencyProperty PeakFallProperty = Register(nameof(PeakFall), 20.0, Change.None, RfDisplay.NotNegative);
    /// <summary>In dB per second.</summary>
    [Category("Movement")] public double PeakFall { get => Get<double>(PeakFallProperty); set => SetValue(PeakFallProperty, value); }

    public static readonly DependencyProperty DisplayStyleProperty = Register(nameof(DisplayStyle), AudioStyle.Bars);
    [Category("Look")] public AudioStyle DisplayStyle { get => Get<AudioStyle>(DisplayStyleProperty); set => SetValue(DisplayStyleProperty, value); }

    public static readonly DependencyProperty ColoringProperty = Register(nameof(Coloring), AudioColoring.Level);
    [Category("Look")] public AudioColoring Coloring { get => Get<AudioColoring>(ColoringProperty); set => SetValue(ColoringProperty, value); }

    public static readonly DependencyProperty BarGapProperty = Register(nameof(BarGap), 2.0, valid: RfDisplay.NotNegative);
    [Category("Look")] public double BarGap { get => Get<double>(BarGapProperty); set => SetValue(BarGapProperty, value); }

    public static readonly DependencyProperty SegmentHeightProperty = Register(nameof(SegmentHeight), 5.0, valid: v => RfDisplay.Finite(v) && v >= 1);
    [Category("Look")] public double SegmentHeight { get => Get<double>(SegmentHeightProperty); set => SetValue(SegmentHeightProperty, value); }

    public static readonly DependencyProperty SegmentGapProperty = Register(nameof(SegmentGap), 2.0, valid: RfDisplay.NotNegative);
    [Category("Look")] public double SegmentGap { get => Get<double>(SegmentGapProperty); set => SetValue(SegmentGapProperty, value); }

    public static readonly DependencyProperty UnlitOpacityProperty = Register(nameof(UnlitOpacity), 0.1, valid: v => v is >= 0 and <= 1);
    /// <summary>Of the segments above the level.</summary>
    [Category("Look")] public double UnlitOpacity { get => Get<double>(UnlitOpacityProperty); set => SetValue(UnlitOpacityProperty, value); }

    public static readonly DependencyProperty LineThicknessProperty = Register(nameof(LineThickness), 1.4, valid: RfDisplay.Positive);
    [Category("Look")] public double LineThickness { get => Get<double>(LineThicknessProperty); set => SetValue(LineThicknessProperty, value); }

    public static readonly DependencyProperty FillOpacityProperty = Register(nameof(FillOpacity), 0.3, valid: v => v is >= 0 and <= 1);
    /// <summary>Under the line, with <see cref="AudioStyle.Filled"/>.</summary>
    [Category("Look")] public double FillOpacity { get => Get<double>(FillOpacityProperty); set => SetValue(FillOpacityProperty, value); }

    public static readonly DependencyProperty BarBrushProperty = Register<Brush?>(nameof(BarBrush), Solid(255, 90, 200, 250));
    /// <summary>Of bars and lines with <see cref="AudioColoring.Solid"/>; the left channel, with both.</summary>
    [Category("Look")] public Brush? BarBrush { get => Get<Brush?>(BarBrushProperty); set => SetValue(BarBrushProperty, value); }

    public static readonly DependencyProperty RightBrushProperty = Register<Brush?>(nameof(RightBrush), Solid(255, 250, 140, 90));
    /// <summary>The right channel, with both. Lines take it whatever the colouring.</summary>
    [Category("Look")] public Brush? RightBrush { get => Get<Brush?>(RightBrushProperty); set => SetValue(RightBrushProperty, value); }

    public static readonly DependencyProperty PeakBrushProperty = Register<Brush?>(nameof(PeakBrush), Solid(220, 235, 238, 245));
    [Category("Look")] public Brush? PeakBrush { get => Get<Brush?>(PeakBrushProperty); set => SetValue(PeakBrushProperty, value); }

    private float[][] _peaks = [];
    private double[][] _held = [];      // seconds

    internal float[] PeaksOf(int channel) => _peaks[channel];

    // Lines can show every bin; bars cannot.
    private protected override bool WantsBins => DisplayStyle is AudioStyle.Line or AudioStyle.Filled;
    private protected override bool ShowsBoth => true;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == DisplayStyleProperty && Bands == AudioBands.Full) Restart();
    }

    private protected override void OnReset()
    {
        _peaks = [.. Enumerable.Range(0, Shown).Select(c => Silent(LevelsOf(c).Length))];
        _held = [.. _peaks.Select(p => new double[p.Length])];
    }

    private protected override void OnLevels(double seconds)
    {
        double hold = PeakHoldTime / 1000;
        float fall = (float)(PeakFall * seconds);
        for (int c = 0; c < Shown; c++)
        {
            float[] levels = LevelsOf(c), peaks = _peaks[c];
            for (int b = 0; b < levels.Length; b++)
            {
                if (levels[b] >= peaks[b]) (peaks[b], _held[c][b]) = (levels[b], 0);
                else if ((_held[c][b] += seconds) > hold) peaks[b] = Math.Max(levels[b], peaks[b] - fall);
            }
        }
    }

    /// <summary>Lets go of all peaks.</summary>
    public void ClearPeaks()
    {
        for (int c = 0; c < _peaks.Length; c++) LevelsOf(c).CopyTo(_peaks[c], 0);
        InvalidateVisual();
    }

    // ── Drawing ──

    private protected override void DrawData(DrawingContext dc, Rect plot)
    {
        if (DisplayStyle is AudioStyle.Bars or AudioStyle.Segments) DrawBars(dc, plot);
        else DrawLines(dc, plot);
    }

    /// <summary>The palette over the whole plot, upwards or to the right.</summary>
    private LinearGradientBrush Gradient(Rect plot, double opacity)
    {
        bool up = Coloring == AudioColoring.Level;
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, Opacity = opacity,
            StartPoint = up ? new(0, plot.Bottom) : new(plot.Left, 0), EndPoint = up ? new(0, plot.Top) : new(plot.Right, 0),
        };
        for (int i = 0; i <= 16; i++) brush.GradientStops.Add(new(Palette.ColorAt(i / 16.0), i / 16.0));
        brush.Freeze();
        return brush;
    }

    private static void Box(StreamGeometryContext g, double left, double top, double right, double bottom)
    {
        g.BeginFigure(new(left, top), true, true);
        g.LineTo(new(right, top), false, false);
        g.LineTo(new(right, bottom), false, false);
        g.LineTo(new(left, bottom), false, false);
    }

    private void DrawBars(DrawingContext dc, Rect plot)
    {
        bool blocks = DisplayStyle == AudioStyle.Segments;
        double pixel = 1 / PixelScale, pitch = Math.Max(pixel, Snap(SegmentHeight + SegmentGap)), block = Math.Max(pixel, pitch - Snap(SegmentGap));
        int most = (int)Math.Ceiling(plot.Height / pitch);
        for (int c = 0; c < Shown; c++)
        {
            float[] levels = LevelsOf(c), peaks = _peaks[c];
            StreamGeometry lit = new(), unlit = new(), caps = new();
            using (StreamGeometryContext on = lit.Open(), off = unlit.Open(), cap = caps.Open())
            {
                for (int b = 0; b < BandEdges.Count; b++)
                {
                    double left = PositionOf(BandEdges[b].Low), right = PositionOf(BandEdges[b].High), gap = Math.Min(BarGap, (right - left) / 2);
                    // Both channels share the place of a band.
                    if (Shown == 2) (left, right) = c == 0 ? (left, (left + right - gap) / 2) : ((left + right - gap) / 2, right - gap);
                    else right -= gap;
                    left = Snap(left);
                    right = Math.Max(left + pixel, Snap(right));
                    double y = Math.Clamp(YOf(levels[b], plot), plot.Top, plot.Bottom), peak = Math.Clamp(YOf(peaks[b], plot), plot.Top, plot.Bottom);
                    if (!blocks)
                    {
                        if (y < plot.Bottom) Box(on, left, y, right, plot.Bottom);
                        if (peak < plot.Bottom - pixel) Box(cap, left, Snap(peak), right, Snap(peak) + Math.Max(pixel, Snap(2)));
                        continue;
                    }
                    int count = (int)Math.Round((plot.Bottom - y) / pitch), top = (int)Math.Round((plot.Bottom - peak) / pitch) - 1;
                    for (int s = 0; s < most; s++)
                    {
                        if (s >= count && UnlitOpacity <= 0) break;
                        double bottom = plot.Bottom - s * pitch;
                        Box(s < count ? on : off, left, bottom - block, right, bottom);
                    }
                    if (top >= 0) Box(cap, left, plot.Bottom - top * pitch - block, right, plot.Bottom - top * pitch);
                }
            }
            lit.Freeze(); unlit.Freeze(); caps.Freeze();
            var brush = Coloring != AudioColoring.Solid ? Gradient(plot, 1) : c == 0 ? BarBrush : RightBrush;
            if (blocks && UnlitOpacity > 0)
            {
                dc.PushOpacity(UnlitOpacity);
                dc.DrawGeometry(brush, null, unlit);
                dc.Pop();
            }
            dc.DrawGeometry(brush, null, lit);
            if (ShowPeaks) dc.DrawGeometry(PeakBrush, null, caps);
        }
    }

    private readonly List<TraceBitmap> _layers = [];
    private float[] _ys = [];

    private void DrawLines(DrawingContext dc, Rect plot)
    {
        int width = Math.Max(1, (int)Math.Round(plot.Width * PixelScale)), height = Math.Max(1, (int)Math.Round(plot.Height * PixelScale)), layer = 0;

        // Draws the shape in white, and lets the brush show through it. So any brush will do.
        void Layer(float[] levels, Brush? brush, double opacity, double thickness, bool filled)
        {
            if (brush is null) return;
            if (layer == _layers.Count) _layers.Add(new());
            var bitmap = _layers[layer++];
            var white = new Color[height];
            Array.Fill(white, Colors.White);
            bitmap.Begin(width, height);
            var ys = LineOf(levels, width, height);
            if (filled) bitmap.Fill(ys, white);
            else bitmap.Stroke(ys, white, (float)(thickness * PixelScale), true);
            dc.PushOpacity(opacity);
            dc.PushOpacityMask(new ImageBrush(bitmap.End()) { ViewportUnits = BrushMappingMode.Absolute, Viewport = plot });
            dc.DrawRectangle(brush, null, plot);
            dc.Pop();
            dc.Pop();
        }

        for (int c = 0; c < Shown; c++)
        {
            // Two lines of one gradient could not be told apart.
            var brush = c == 1 ? RightBrush : Coloring == AudioColoring.Solid ? BarBrush : Gradient(plot, 1);
            if (DisplayStyle == AudioStyle.Filled) Layer(LevelsOf(c), brush, FillOpacity, 0, true);
            Layer(LevelsOf(c), brush, 1, LineThickness, false);
            if (ShowPeaks) Layer(_peaks[c], c == 1 ? RightBrush : PeakBrush, 0.55, 1, false);
        }
    }

    /// <summary>A line through the levels, as one height in pixels per column.</summary>
    private ReadOnlySpan<float> LineOf(float[] levels, int width, int height)
    {
        if (_ys.Length != width) _ys = new float[width];
        LevelLine(levels, _ys);
        float top = (float)ReferenceLevel, scale = (float)(height / LevelRange);
        for (int x = 0; x < width; x++) _ys[x] = Math.Clamp((top - _ys[x]) * scale, -100, height + 100);
        return _ys;
    }
}
