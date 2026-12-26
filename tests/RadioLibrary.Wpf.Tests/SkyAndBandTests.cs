using System.Windows;
using System.Windows.Media;

namespace RadioLibrary.Tests;

public class SkyAndBandTests
{
    private static readonly Color Red = Colors.Red, Lime = Colors.Lime, Blue = Colors.Blue;

    private static int Count(Color[,] pixels, Color color) => pixels.Cast<Color>().Count(p => p == color);

    [Fact]
    public void The_strip_follows_the_spectrum() => Wpf.Run(() =>
    {
        var spectrum = new RfSpectrum().Bare();
        var strip = new BandStrip
        {
            SyncWith = spectrum, TunedBrush = null, Bands = [new(20, 60, "", Brushes.Red), new(30, 40, "", Brushes.Lime), new(80, 200, "", Brushes.Blue)],
        }.Sized(100, 18);
        var pixels = strip.Render();
        // The narrow one lies on top.
        Assert.Equal([Red, Lime, Red, Blue], new[] { 25, 35, 50, 90 }.Select(x => pixels[x, 9]));
        Assert.NotEqual(Red, pixels[10, 9]);
        Assert.NotEqual(Red, pixels[70, 9]);

        spectrum.CenterFrequency = 30;
        spectrum.Zoom = 2;
        pixels = strip.Render();
        // 5 to 55 now
        Assert.Equal([Lime, Red], new[] { 60, 90 }.Select(x => pixels[x, 9]));
        strip.SyncWith = null;
        Assert.Equal(0, Count(strip.Render(), Red));
    });

    [Fact]
    public void Clicks_on_the_strip() => Wpf.Run(() =>
    {
        var spectrum = new RfSpectrum { TuningStep = 1 }.Bare();
        var strip = new BandStrip { SyncWith = spectrum, Bands = [new(20, 60, "wide"), new(30, 40, "narrow")], Markers = [new(35, "FT8"), new(70, "")] }.Sized(100, 40);
        strip.Render();
        var clicked = new List<string>();
        strip.BandClick += (_, e) => clicked.Add(e.Band.Label);
        Assert.True(strip.Press(new(35, 5)));
        Assert.True(strip.Press(new(50, 5)));
        Assert.False(strip.Press(new(90, 5)));
        Assert.Equal(["narrow", "wide"], clicked);
        Assert.True(strip.Press(new(70, 30)));
        Assert.Equal(70, spectrum.TunedFrequency);
        // The name counts too.
        Assert.True(strip.Press(new(45, 30)));
        Assert.Equal(35, spectrum.TunedFrequency);
        Assert.Equal(2, clicked.Count);
    });

    [Fact]
    public void The_strip_asks_for_the_rows_it_needs() => Wpf.Run(() =>
    {
        var strip = new BandStrip();
        strip.Measure(new(300, double.PositiveInfinity));
        double one = strip.DesiredSize.Height;
        strip.Markers = [new(1)];
        strip.Measure(new(300, double.PositiveInfinity));
        Assert.Equal(2 * one, strip.DesiredSize.Height);
    });

    [Fact]
    public void Directions_in_the_sky() => Wpf.Run(() =>
    {
        var plot = new SkyPlot().Sized(300, 240);
        Assert.Equal(new(150, 120), plot.PositionOf(77, 90));
        Assert.True(plot.PositionOf(0, 0).Y < 60 && plot.PositionOf(90, 0).X > 200);
        for (int azimuth = 0; azimuth < 360; azimuth += 35)
        {
            var back = plot.DirectionAt(plot.PositionOf(azimuth, 40))!.Value;
            Assert.Equal(azimuth, back.Azimuth, 6);
            Assert.Equal(40, back.Elevation, 6);
        }
        Assert.Null(plot.DirectionAt(new(2, 2)));
        // Over the top
        Assert.True((plot.PositionOf(10, 120) - plot.PositionOf(190, 60)).Length < 1e-9);
        SkyPoint? clicked = null;
        plot.SkyClick += (_, e) => clicked = e.Point;
        Assert.True(plot.Press(plot.PositionOf(90, 45)));
        Assert.Equal(90, clicked!.Value.Azimuth, 6);
        Assert.False(plot.Press(new(1, 1)));
    });

    [Fact]
    public void Draws_the_way_the_satellites_and_the_rotator() => Wpf.Run(() =>
    {
        var plot = new SkyPlot { TrackBrush = Brushes.Blue, PointBrush = Brushes.Red, RotatorBrush = Brushes.Lime }.Sized(300, 300);
        var empty = plot.Render();
        Assert.Equal(0, Count(empty, Red) + Count(empty, Blue) + Count(empty, Lime));
        plot.Track = Enumerable.Range(0, 30).Select(n => new SkyPoint(200 + n * 5, 50 - Math.Abs(n - 15) * 3.4)).ToArray();
        plot.Points = [new(90, 30, "ISS"), new(10, -5, "below"), new(double.NaN, 5)];
        plot.RotatorAzimuth = 300;
        plot.RotatorElevation = 20;
        var pixels = plot.Render();
        var at = plot.PositionOf(90, 30);
        Assert.Equal(Red, pixels[(int)at.X, (int)at.Y]);
        Assert.True(Count(pixels, Blue) > 100 && Count(pixels, Lime) > 20);
        var below = plot.PositionOf(10, 0);
        Assert.NotEqual(Red, pixels[(int)below.X, (int)below.Y]);
    });

    [Fact]
    public void Tiny_sizes_do_no_harm() => Wpf.Run(() =>
    {
        foreach (double size in new[] { 1.0, 8, 30, 50 })
        {
            new SkyPlot { Track = [new(0, 0, "a"), new(5, 5, "b")], Points = [new(1, 2, "long name")], RotatorAzimuth = 3 }.Sized(size, size).Render();
            new BandStrip { SyncWith = new RfSpectrum(), Bands = [new(0, 1e9, "x")], Markers = [new(1, "y")] }.Sized(size, size).Render();
        }
    });
}
