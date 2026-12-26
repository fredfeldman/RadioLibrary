using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioLibrary;

public sealed class BandClickEventArgs(RfBand band) : EventArgs
{
    public RfBand Band { get; } = band;
}

/// <summary>A narrow strip that tells which bands and stations are above or below it in a spectrum: a band plan.</summary>
/// <remarks>Give it the same width and left edge as the display. A click on a marker tunes there.</remarks>
public class BandStrip : Control
{
    // The brushes come first: the properties below use them as defaults, and statics initialise in order.
    private static readonly Brush DefaultText = RfDisplay.Solid(255, 235, 240, 248);
    private static readonly Brush DefaultMarker = RfDisplay.Solid(255, 255, 215, 90);
    private static readonly Brush DefaultBand = RfDisplay.Solid(255, 52, 78, 120);
    private static readonly Brush DefaultTuned = RfDisplay.Solid(255, 255, 90, 90);

    private readonly List<(Rect Area, RfMarker Marker)> _drawn = [];

    static BandStrip()
    {
        FocusableProperty.OverrideMetadata(typeof(BandStrip), new FrameworkPropertyMetadata(false));
        ClipToBoundsProperty.OverrideMetadata(typeof(BandStrip), new PropertyMetadata(true));
        BackgroundProperty.OverrideMetadata(typeof(BandStrip), new FrameworkPropertyMetadata(RfDisplay.Solid(255, 13, 15, 22), FrameworkPropertyMetadataOptions.AffectsRender));
    }

    /// <summary>A click on a band, but not on a marker in it.</summary>
    public event EventHandler<BandClickEventArgs>? BandClick;

    private static DependencyProperty Register<T>(string name, T value, bool measure = false) => DependencyProperty.Register(name, typeof(T), typeof(BandStrip),
        new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender | (measure ? FrameworkPropertyMetadataOptions.AffectsMeasure : 0)));

    public static readonly DependencyProperty SyncWithProperty = DependencyProperty.Register(nameof(SyncWith), typeof(RfDisplay), typeof(BandStrip),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((BandStrip)d).Follow((RfDisplay?)e.NewValue)));
    /// <summary>The spectrum or waterfall whose frequencies it shows.</summary>
    [Category("Data")] public RfDisplay? SyncWith { get => (RfDisplay?)GetValue(SyncWithProperty); set => SetValue(SyncWithProperty, value); }

    public static readonly DependencyProperty BandsProperty = Register<IEnumerable<RfBand>?>(nameof(Bands), null);
    /// <summary>Narrow ones are drawn over wide ones. Set a new list to change it.</summary>
    [Category("Data")] public IEnumerable<RfBand>? Bands { get => (IEnumerable<RfBand>?)GetValue(BandsProperty); set => SetValue(BandsProperty, value); }

    public static readonly DependencyProperty MarkersProperty = Register<IEnumerable<RfMarker>?>(nameof(Markers), null, measure: true);
    /// <summary>In a row of their own. Set a new list to change it.</summary>
    [Category("Data")] public IEnumerable<RfMarker>? Markers { get => (IEnumerable<RfMarker>?)GetValue(MarkersProperty); set => SetValue(MarkersProperty, value); }

    public static readonly DependencyProperty BandBrushProperty = Register<Brush?>(nameof(BandBrush), DefaultBand);
    /// <summary>For bands without one of their own.</summary>
    [Category("Look")] public Brush? BandBrush { get => (Brush?)GetValue(BandBrushProperty); set => SetValue(BandBrushProperty, value); }

    public static readonly DependencyProperty MarkerBrushProperty = Register<Brush?>(nameof(MarkerBrush), DefaultMarker);
    /// <summary>For markers without one of their own.</summary>
    [Category("Look")] public Brush? MarkerBrush { get => (Brush?)GetValue(MarkerBrushProperty); set => SetValue(MarkerBrushProperty, value); }

    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush), DefaultText);
    [Category("Look")] public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    public static readonly DependencyProperty TunedBrushProperty = Register<Brush?>(nameof(TunedBrush), DefaultTuned);
    /// <summary>The line at the tuned frequency. Null shows none.</summary>
    [Category("Look")] public Brush? TunedBrush { get => (Brush?)GetValue(TunedBrushProperty); set => SetValue(TunedBrushProperty, value); }

    // What the drawing depends on in the other one. Bindings do not keep this alive, as events would.
    private static readonly (DependencyProperty Mine, string Path)[] Followed =
        [.. new[] { "CenterFrequency", "Span", "Zoom", "PanOffset", "AxisWidth", "PlotMargin", "TunedFrequency", "ActualWidth" }
            .Select(path => (DependencyProperty.Register("Followed" + path, typeof(object), typeof(BandStrip), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender)), path))];

    private void Follow(RfDisplay? display)
    {
        foreach (var (mine, path) in Followed)
            if (display is null) BindingOperations.ClearBinding(this, mine);
            else BindingOperations.SetBinding(this, mine, new Binding(path) { Source = display, Mode = BindingMode.OneWay });
    }

    private double Row => Math.Ceiling(FontSize * 1.5);

    protected override Size MeasureOverride(Size constraint)
    {
        double height = Row * (Markers?.Any() == true ? 2 : 1);
        return new(double.IsFinite(constraint.Width) ? constraint.Width : 200, Math.Min(height, constraint.Height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new(RenderSize));
        _drawn.Clear();
        if (SyncWith is not { } display) return;
        var plot = display.PlotArea;
        if (!(plot.Width > 1)) return;
        bool marks = Markers?.Any() == true;
        double height = marks ? Math.Min(Row, ActualHeight / 2) : ActualHeight;
        dc.PushClip(new RectangleGeometry(new(plot.Left, 0, plot.Width, ActualHeight)));
        double pixels = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string text, double size, Brush? brush) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), size, brush, pixels) { MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

        // Names go where no narrower band lies over them.
        var bands = (Bands ?? []).Where(b => b.Stop > display.ViewStart && b.Start < display.ViewStart + display.ViewSpan).OrderByDescending(b => b.Stop - b.Start).ToArray();
        var areas = bands.Select(b => (Left: Math.Max(plot.Left, display.PositionOf(b.Start)), Right: Math.Min(plot.Right, display.PositionOf(b.Stop)))).ToArray();
        for (int n = 0; n < bands.Length; n++)
        {
            var (left, right) = areas[n];
            // Narrow ones must still be seen.
            dc.DrawRectangle(bands[n].Brush ?? BandBrush, null, new(left, 1, Math.Max(2, right - left - 1), Math.Max(0, height - 2)));
        }
        for (int n = 0; n < bands.Length; n++)
        {
            double free = areas[n].Left, best = 0, at = 0;
            foreach (var (left, right) in areas[(n + 1)..].Append((areas[n].Right, areas[n].Right)).OrderBy(a => a.Item1))
            {
                if (left - free > best) (best, at) = (left - free, free);
                free = Math.Max(free, right);
            }
            if (best < 24 || bands[n].Label == "") continue;
            var text = Text(bands[n].Label, FontSize, TextBrush);
            double width = Math.Min(text.WidthIncludingTrailingWhitespace, best - 8);
            text.MaxTextWidth = Math.Max(1, width + 1);
            dc.DrawText(text, new(at + (best - width) / 2, (height - text.Height) / 2));
        }

        if (marks)
        {
            double free = double.NegativeInfinity;
            var seen = Markers!.OrderBy(m => m.Frequency).Select(m => (Marker: m, X: display.PositionOf(m.Frequency))).Where(m => m.X >= plot.Left && m.X <= plot.Right).ToArray();
            for (int n = 0; n < seen.Length; n++)
            {
                var (marker, x) = seen[n];
                var brush = marker.Brush ?? MarkerBrush;
                dc.DrawRectangle(brush, null, new(x - 0.75, height, 1.5, ActualHeight - height));
                var text = Text(marker.Label, FontSize * 0.9, brush);
                double width = text.WidthIncludingTrailingWhitespace;
                // At the right edge there is room on the left only.
                double from = x + 4 + width > plot.Right ? x - 4 - width : x + 4;
                // A name that the next line would run through is left out. The mouse tells it, and so does more zoom.
                bool fits = from >= free && (n + 1 == seen.Length || seen[n + 1].X - x < 1 || from + width < seen[n + 1].X);
                if (fits)
                {
                    dc.DrawText(text, new(from, height + (ActualHeight - height - text.Height) / 2));
                    free = Math.Max(from + width, x) + 6;
                }
                double begin = fits ? Math.Min(from, x) : x;
                _drawn.Add((new(begin - 3, height, (fits ? width + 4 : 0) + 6, Math.Max(0, ActualHeight - height)), marker));
            }
        }
        double tuned = display.PositionOf(display.TunedFrequency);
        if (TunedBrush is not null && tuned >= plot.Left && tuned <= plot.Right) dc.DrawRectangle(TunedBrush, null, new(tuned - 0.75, 0, 1.5, ActualHeight));
        dc.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = Press(e.GetPosition(this));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at = e.GetPosition(this);
        var marker = _drawn.FindLast(d => d.Area.Contains(at)).Marker;
        (Cursor, ToolTip) = marker is null ? (null, null) : (Cursors.Hand, marker.Label);
    }

    internal bool Press(Point at)
    {
        if (SyncWith is not { } display) return false;
        // The last drawn lies on top.
        if (_drawn.FindLast(d => d.Area.Contains(at)).Marker is { } marker) { display.Click(marker.Frequency); return true; }
        double hz = display.FrequencyAt(at.X);
        if (at.X < display.PlotArea.Left || at.X > display.PlotArea.Right || Bands?.Where(b => hz >= b.Start && hz <= b.Stop).MinBy(b => b.Stop - b.Start) is not { } band) return false;
        BandClick?.Invoke(this, new(band));
        return true;
    }
}
