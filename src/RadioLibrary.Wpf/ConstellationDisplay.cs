using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using RadioLibrary.Dsp;

namespace RadioLibrary;

/// <summary>The symbols of a PSK or QAM signal as points, I to the right and Q up. <see cref="SymbolTracker"/> gives them.</summary>
public sealed class ConstellationDisplay : SampleDisplay
{
    private readonly HeatBitmap _bitmap = new();
    private readonly Queue<(float I, float Q)> _points = new();
    private int _most;

    static ConstellationDisplay()
    {
        ChannelCountProperty.OverrideMetadata(typeof(ConstellationDisplay), new FrameworkPropertyMetadata(2));
        RangeProperty.OverrideMetadata(typeof(ConstellationDisplay), new FrameworkPropertyMetadata(1.6));
    }

    public static readonly DependencyProperty ModulationProperty = Register<ConstellationDisplay, SignalKind>(nameof(Modulation), SignalKind.Unknown);
    /// <summary>Shows where the points belong, and how close they are. Those without a constellation show nothing.</summary>
    [Category("Data")] public SignalKind Modulation { get => Get<SignalKind>(ModulationProperty); set => SetValue(ModulationProperty, value); }

    public static readonly DependencyProperty PointCountProperty = Register<ConstellationDisplay, int>(nameof(PointCount), 500, valid: v => v is >= 1 and <= 100_000);
    /// <summary>How many symbols are seen at once.</summary>
    [Category("Data")] public int PointCount { get => Get<int>(PointCountProperty); set => SetValue(PointCountProperty, value); }

    public static readonly DependencyProperty PointSizeProperty = Register<ConstellationDisplay, double>(nameof(PointSize), 3.0, valid: v => v is >= 1 and <= 50);
    [Category("Look")] public double PointSize { get => Get<double>(PointSizeProperty); set => SetValue(PointSizeProperty, value); }

    public static readonly DependencyProperty PaletteProperty = Register<ConstellationDisplay, RfPalette>(nameof(Palette), RfPalette.FromColors("Tube", Color.FromRgb(20, 90, 60), Color.FromRgb(70, 230, 130), Color.FromRgb(240, 255, 200)), valid: v => v is not null);
    /// <summary>From where few points lie to where many do.</summary>
    [Category("Look")] public RfPalette Palette { get => Get<RfPalette>(PaletteProperty); set => SetValue(PaletteProperty, value); }

    public static readonly DependencyProperty IdealBrushProperty = Register<ConstellationDisplay, Brush?>(nameof(IdealBrush), RfDisplay.Solid(255, 255, 110, 90));
    /// <summary>The crosses where the points belong.</summary>
    [Category("Look")] public Brush? IdealBrush { get => Get<Brush?>(IdealBrushProperty); set => SetValue(IdealBrushProperty, value); }

    /// <summary>In dB, how close the points that are shown are to where they belong, called MER. NaN if that is not known.</summary>
    public double ErrorRatio
    {
        get
        {
            if (_points.Count == 0 || !SymbolTracker.HasPoints(Modulation)) return double.NaN;
            var ideal = SymbolTracker.Points(Modulation);
            double error = 0;
            foreach (var (i, q) in _points)
            {
                double least = double.MaxValue;
                foreach (var p in ideal) least = Math.Min(least, (p.Real - i) * (p.Real - i) + (p.Imaginary - q) * (p.Imaginary - q));
                error += least;
            }
            return -10 * Math.Log10(Math.Max(error / _points.Count, 1e-9));
        }
    }

    /// <summary>The largest square that fits.</summary>
    public override Rect PlotArea
    {
        get
        {
            var all = base.PlotArea;
            if (all.IsEmpty) return all;
            double side = Math.Min(all.Width, all.Height), scale = PixelScale;
            return new(all.Left + Math.Round((all.Width - side) / 2 * scale) / scale, all.Top + Math.Round((all.Height - side) / 2 * scale) / scale, side, side);
        }
    }

    private protected override void Restart() => _points.Clear();
    private protected override void Begin() => _most = PointCount;

    private protected override bool Take(float first, float second)
    {
        _points.Enqueue((first, second));
        while (_points.Count > _most) _points.Dequeue();
        return true;
    }

    private protected override void DrawGrid(DrawingContext dc, Rect plot, Pen? pen)
    {
        foreach (double part in new[] { 0, 0.25, 0.5, 0.75, 1 })
        {
            GridLine(dc, plot, pen, part, true);
            GridLine(dc, plot, pen, part, false);
        }
    }

    private protected override string? Readout => double.IsNaN(ErrorRatio) ? null : string.Create(CultureInfo.InvariantCulture, $"MER {ErrorRatio:0.0} dB");

    private protected override void DrawData(DrawingContext dc, Rect plot, int width, int height)
    {
        double range = Range;
        if (double.IsNaN(range)) range = _points.Count == 0 ? 1 : Math.Max(1e-9, 1.1 * _points.Max(p => Math.Max(Math.Abs(p.I), Math.Abs(p.Q))));
        if (_points.Count > 0)
        {
            _bitmap.Begin(width, height);
            double radius = PointSize / 2 * PixelScale;
            int n = 0;
            // The oldest are the dimmest.
            foreach (var (i, q) in _points) _bitmap.Dot(width / 2.0 * (1 + i / range), height / 2.0 * (1 - q / range), radius, 0.15f + 0.6f * ++n / _points.Count);
            dc.DrawImage(_bitmap.End(HeatBitmap.Fade(Palette), true), plot);
        }
        if (!SymbolTracker.HasPoints(Modulation)) return;
        var pen = PenOf(IdealBrush);
        foreach (Complex p in SymbolTracker.Points(Modulation))
        {
            double x = plot.Left + plot.Width / 2 * (1 + p.Real / range), y = plot.Top + plot.Height / 2 * (1 - p.Imaginary / range);
            dc.DrawLine(pen, new(x - 4, y), new(x + 4, y));
            dc.DrawLine(pen, new(x, y - 4), new(x, y + 4));
        }
    }
}
