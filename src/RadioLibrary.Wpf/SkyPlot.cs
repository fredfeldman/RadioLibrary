using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>A place in the sky.</summary>
/// <param name="Azimuth">In degrees from north, by east.</param>
/// <param name="Elevation">In degrees from the horizon. Below 0 it is not shown.</param>
public readonly record struct SkyPoint(double Azimuth, double Elevation, string Label = "");

public sealed class SkyClickEventArgs(SkyPoint point) : EventArgs
{
    public SkyPoint Point { get; } = point;
}

/// <summary>The sky from below: north is up, east is right, and the middle is straight above. For satellites and rotators.</summary>
public class SkyPlot : Control
{
    // The brushes come first: the properties below use them as defaults, and statics initialise in order.
    private static readonly Brush DefaultText = RfDisplay.Solid(255, 190, 200, 215);
    private static readonly Brush DefaultGrid = RfDisplay.Solid(255, 52, 60, 78);
    private static readonly Brush DefaultSky = RfDisplay.Solid(255, 20, 24, 36);
    private static readonly Brush DefaultTrack = RfDisplay.Solid(255, 80, 170, 255);
    private static readonly Brush DefaultPoint = RfDisplay.Solid(255, 255, 215, 90);
    private static readonly Brush DefaultRotator = RfDisplay.Solid(255, 80, 200, 120);

    static SkyPlot()
    {
        FocusableProperty.OverrideMetadata(typeof(SkyPlot), new FrameworkPropertyMetadata(false));
        ClipToBoundsProperty.OverrideMetadata(typeof(SkyPlot), new PropertyMetadata(true));
        BackgroundProperty.OverrideMetadata(typeof(SkyPlot), new FrameworkPropertyMetadata(RfDisplay.Solid(255, 13, 15, 22), FrameworkPropertyMetadataOptions.AffectsRender));
        PaddingProperty.OverrideMetadata(typeof(SkyPlot), new FrameworkPropertyMetadata(new Thickness(6), FrameworkPropertyMetadataOptions.AffectsRender));
    }

    /// <summary>A click into the sky: turn the rotator there, or choose what is near.</summary>
    public event EventHandler<SkyClickEventArgs>? SkyClick;

    private static DependencyProperty Register<T>(string name, T value, Predicate<T>? valid = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(SkyPlot), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender), valid is null ? null : v => valid((T)v));

    public static readonly DependencyProperty TrackProperty = Register<IEnumerable<SkyPoint>?>(nameof(Track), null);
    /// <summary>The way of a satellite. Labels of the points, such as times, are written beside them. Set a new list to change it.</summary>
    [Category("Data")] public IEnumerable<SkyPoint>? Track { get => (IEnumerable<SkyPoint>?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public static readonly DependencyProperty PointsProperty = Register<IEnumerable<SkyPoint>?>(nameof(Points), null);
    /// <summary>What is in the sky now, with names. Set a new list to change it.</summary>
    [Category("Data")] public IEnumerable<SkyPoint>? Points { get => (IEnumerable<SkyPoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    public static readonly DependencyProperty RotatorAzimuthProperty = Register(nameof(RotatorAzimuth), double.NaN, RfDisplay.FiniteOrNaN);
    /// <summary>In degrees, as the rotator tells. NaN shows none.</summary>
    [Category("Data")] public double RotatorAzimuth { get => (double)GetValue(RotatorAzimuthProperty); set => SetValue(RotatorAzimuthProperty, value); }

    public static readonly DependencyProperty RotatorElevationProperty = Register(nameof(RotatorElevation), 0.0, RfDisplay.Finite);
    /// <summary>In degrees. Over 90 it has gone over the top.</summary>
    [Category("Data")] public double RotatorElevation { get => (double)GetValue(RotatorElevationProperty); set => SetValue(RotatorElevationProperty, value); }

    public static readonly DependencyProperty BeamWidthProperty = Register(nameof(BeamWidth), 20.0, v => v is > 0 and <= 180);
    /// <summary>In degrees, how wide the antenna hears: the circle at the rotator.</summary>
    [Category("Data")] public double BeamWidth { get => (double)GetValue(BeamWidthProperty); set => SetValue(BeamWidthProperty, value); }

    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush), DefaultText);
    [Category("Look")] public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    public static readonly DependencyProperty GridBrushProperty = Register<Brush?>(nameof(GridBrush), DefaultGrid);
    [Category("Look")] public Brush? GridBrush { get => (Brush?)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    public static readonly DependencyProperty SkyBrushProperty = Register<Brush?>(nameof(SkyBrush), DefaultSky);
    [Category("Look")] public Brush? SkyBrush { get => (Brush?)GetValue(SkyBrushProperty); set => SetValue(SkyBrushProperty, value); }

    public static readonly DependencyProperty TrackBrushProperty = Register<Brush?>(nameof(TrackBrush), DefaultTrack);
    [Category("Look")] public Brush? TrackBrush { get => (Brush?)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    public static readonly DependencyProperty PointBrushProperty = Register<Brush?>(nameof(PointBrush), DefaultPoint);
    [Category("Look")] public Brush? PointBrush { get => (Brush?)GetValue(PointBrushProperty); set => SetValue(PointBrushProperty, value); }

    public static readonly DependencyProperty RotatorBrushProperty = Register<Brush?>(nameof(RotatorBrush), DefaultRotator);
    [Category("Look")] public Brush? RotatorBrush { get => (Brush?)GetValue(RotatorBrushProperty); set => SetValue(RotatorBrushProperty, value); }

    private double Letter => FontSize * 1.5;
    private Point Middle => new(Padding.Left + (ActualWidth - Padding.Left - Padding.Right) / 2, Padding.Top + (ActualHeight - Padding.Top - Padding.Bottom) / 2);
    private double Radius => Math.Min(ActualWidth - Padding.Left - Padding.Right, ActualHeight - Padding.Top - Padding.Bottom) / 2 - Letter;

    /// <summary>Where a direction is drawn.</summary>
    public Point PositionOf(double azimuth, double elevation)
    {
        // Over the top is the other side.
        if (elevation > 90) (azimuth, elevation) = (azimuth + 180, 180 - elevation);
        double r = Radius * (90 - elevation) / 90, angle = azimuth * Math.PI / 180;
        return new(Middle.X + r * Math.Sin(angle), Middle.Y - r * Math.Cos(angle));
    }

    /// <summary>The direction at a point, or null outside the sky.</summary>
    public SkyPoint? DirectionAt(Point at)
    {
        double x = at.X - Middle.X, y = Middle.Y - at.Y, r = Math.Sqrt(x * x + y * y) / Radius;
        if (!(Radius > 0) || r > 1) return null;
        double azimuth = Math.Atan2(x, y) * 180 / Math.PI;
        return new(azimuth < 0 ? azimuth + 360 : azimuth, 90 * (1 - r));
    }

    protected override Size MeasureOverride(Size constraint) => new(Math.Min(260, constraint.Width), Math.Min(260, constraint.Height));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new(RenderSize));
        double radius = Radius;
        if (!(radius > 10)) return;
        var middle = Middle;
        double pixels = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string text, double size, Brush? brush) =>
            new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), size, brush, pixels);
        void Centered(FormattedText text, Point at) => dc.DrawText(text, new(at.X - text.Width / 2, at.Y - text.Height / 2));

        var grid = new Pen(GridBrush, 1);
        dc.DrawEllipse(SkyBrush, new(GridBrush, 1.5), middle, radius, radius);
        foreach (int elevation in new[] { 30, 60 })
        {
            dc.DrawEllipse(null, grid, middle, radius * (90 - elevation) / 90, radius * (90 - elevation) / 90);
            if (radius > 60) dc.DrawText(Text(elevation + "°", FontSize * 0.8, GridBrush), PositionOf(0, elevation) + new Vector(3, 0));
        }
        for (int azimuth = 0; azimuth < 180; azimuth += 30) dc.DrawLine(grid, PositionOf(azimuth, 0), PositionOf(azimuth + 180, 0));
        foreach (var (name, azimuth) in new[] { ("N", 0), ("E", 90), ("S", 180), ("W", 270) }) Centered(Text(name, FontSize, TextBrush), PositionOf(azimuth, -90 * Letter * 0.55 / radius));

        dc.PushClip(new EllipseGeometry(middle, radius + 6, radius + 6));
        if (!double.IsNaN(RotatorAzimuth))
        {
            var at = PositionOf(RotatorAzimuth, Math.Max(0, RotatorElevation));
            double beam = radius * BeamWidth / 180;
            var pen = new Pen(RotatorBrush, 1.5);
            dc.DrawEllipse(null, pen, at, beam, beam);
            dc.DrawLine(pen, at - new Vector(6, 0), at + new Vector(6, 0));
            dc.DrawLine(pen, at - new Vector(0, 6), at + new Vector(0, 6));
        }
        dc.Pop();

        var track = (Track ?? []).Where(p => double.IsFinite(p.Azimuth) && double.IsFinite(p.Elevation)).ToArray();
        if (track.Length > 1)
        {
            var line = new StreamGeometry();
            using (var context = line.Open())
            {
                bool drawing = false;
                foreach (var p in track)
                {
                    // At rise and set it may be a hair below.
                    var at = PositionOf(p.Azimuth, Math.Max(0, p.Elevation));
                    if (p.Elevation < -0.5) drawing = false;
                    else if (drawing) context.LineTo(at, true, true);
                    else { context.BeginFigure(at, false, false); drawing = true; }
                }
            }
            line.Freeze();
            dc.DrawGeometry(null, new(TrackBrush, 2) { LineJoin = PenLineJoin.Round }, line);
        }
        foreach (var p in track.Where(p => p.Label != "" && p.Elevation >= -0.5)) Named(p, 3, TrackBrush, FontSize * 0.85);
        foreach (var p in (Points ?? []).Where(p => p.Elevation >= 0 && double.IsFinite(p.Azimuth))) Named(p, 5, PointBrush, FontSize);

        void Named(SkyPoint p, double size, Brush? brush, double font)
        {
            var at = PositionOf(p.Azimuth, Math.Max(0, p.Elevation));
            dc.DrawEllipse(brush, null, at, size, size);
            if (p.Label == "") return;
            var text = Text(p.Label, font, brush);
            // On the side with more room, and always within the control
            double x = at.X > middle.X ? at.X - size - 3 - text.Width : at.X + size + 3;
            dc.DrawText(text, new(Math.Clamp(x, 0, Math.Max(0, ActualWidth - text.Width)), Math.Clamp(at.Y - text.Height / 2, 0, Math.Max(0, ActualHeight - text.Height))));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = Press(e.GetPosition(this));
    }

    internal bool Press(Point at)
    {
        if (DirectionAt(at) is not { } direction) return false;
        SkyClick?.Invoke(this, new(direction));
        return true;
    }
}
