using System.Windows;
using System.Windows.Media;

namespace RadioLibrary.Tests;

public class Waterfall3DTests
{
    private static RfWaterfall3D Landscape(double skew = 0)
    {
        var w = new RfWaterfall3D { DepthLines = 11, Tilt = 0.5, BackWidth = 0.5, Skew = skew, Fade = 0, ShowTimes = false }.Bare(100);
        w.PlotBackground = Brushes.Black;
        return w;
    }

    [Fact]
    public void The_front_line_stands_on_the_frequency_axis() => Wpf.Run(() =>
    {
        var w = Landscape();
        w.Push(Wpf.Tone(30));
        var pixels = w.Render();
        Assert.True(pixels[30, 30].R > 100);        // a peak of the whole range
        Assert.Equal(Colors.Black, pixels[33, 30]);
        Assert.Equal((0, 30), (w.Pick(new(30.5, 40)).Age, (int)w.Pick(new(30.5, 40)).Frequency));
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_click_on_a_distant_signal_finds_its_frequency(double skew) => Wpf.Run(() =>
    {
        var w = Landscape(skew);
        w.Push(Wpf.Tone(20));
        for (int i = 0; i < 10; i++) w.Push(Wpf.Tone(0, level: -100));
        var pixels = w.Render();
        // The far edge is half as wide, at half the height, and the signal rises from there.
        double left = 25 + skew * 25;
        var place = new Point(left + 20.5 * 0.5, 30);
        Assert.True(pixels[(int)place.X, 30].R > 100);
        var (age, frequency) = w.Pick(place);
        Assert.Equal(10, age);
        Assert.InRange(frequency, 19, 22);
        w.Press(place);
        w.Release();
        Assert.InRange(w.TunedFrequency, 19, 22);
    });

    [Fact]
    public void Near_signals_hide_distant_ones() => Wpf.Run(() =>
    {
        var w = Landscape();
        w.Push(Wpf.Tone(50, level: -50));
        w.Push([.. Enumerable.Repeat(0f, 100)]);
        w.Render();
        for (int y = 20; y < 100; y++) Assert.Equal(0, w.Pick(new(50, y)).Age);
    });

    [Fact]
    public void The_right_button_turns_it() => Wpf.Run(() =>
    {
        var w = Landscape();
        w.BeginTurn(new(50, 50));
        w.Turn(new(75, 40));
        Assert.Equal((0.5, 0.6), (w.Skew, Math.Round(w.Tilt, 9)));
        w.Turn(new(500, 500));
        Assert.Equal((1.0, 0.05), (w.Skew, w.Tilt));
    });

    [Fact]
    public void Another_depth_keeps_the_newest() => Wpf.Run(() =>
    {
        var w = Landscape();
        for (int i = 0; i < 11; i++) w.Push(Wpf.Tone(i));
        w.DepthLines = 4;
        // The others are kept, to look back at.
        Assert.Equal(11, w.LineCount);
        w.Push(Wpf.Tone(40));
        w.Render();
        Assert.Equal(12, w.LineCount);
        Assert.Equal(40, (int)w.Pick(new(40.5, 50)).Frequency);
    });
}
