using System.Windows.Media;

namespace RadioLibrary.Tests;

public class WaterfallTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static int[] Lit(Color[,] pixels, int y) =>
        [.. Enumerable.Range(0, pixels.GetLength(0)).Where(x => pixels[x, y] == Colors.White)];

    [Theory]
    [InlineData(WaterfallDirection.NewestAtTop)]
    [InlineData(WaterfallDirection.NewestAtBottom)]
    public void Lines_scroll_past_the_height_of_the_picture(WaterfallDirection direction) => Wpf.Run(() =>
    {
        var w = new RfWaterfall { Direction = direction }.Bare();
        for (int i = 0; i < 53; i++)
        {
            w.Push(Wpf.Tone(i));
            if (i == 3) w.Render();     // from here on, line by line
        }
        var scrolled = w.Render();
        w.Gamma = 2;                    // and once painted anew
        foreach (var pixels in new[] { scrolled, w.Render() })
            for (int age = 0; age < 20; age++)
                Assert.Equal([52 - age], Lit(pixels, direction == WaterfallDirection.NewestAtTop ? age : 19 - age));
    });

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void One_line_is_one_sharp_row_at_any_scaling_of_the_screen(double scale) => Wpf.Run(() =>
    {
        var w = new RfWaterfall().Bare(20, scale);
        int bins = (int)(100 * scale), rows = (int)(20 * scale);
        for (int i = 0; i < rows + 13; i++)
        {
            w.Push(Wpf.Tone(i, bins));
            if (i == 3) w.Render(scale);
        }
        var pixels = w.Render(scale);
        for (int age = 0; age < rows; age++) Assert.Equal([rows + 12 - age], Lit(pixels, age));
    });

    [Fact]
    public void The_time_axis_scrolls_into_the_past() => Wpf.Run(() =>
    {
        var w = new RfWaterfall().Bare();
        w.AxisWidth = 50;
        w.Sized(150, 20);
        for (int i = 0; i < 40; i++) w.Push(Wpf.Tone(i));
        w.Press(new(10, 15));
        w.Move(new(10, 5));
        Assert.Equal(10, w.ScrollOffset);
        w.Release();
        w.Wheel(new(10, 5), 1, false);
        Assert.Equal(0, w.ScrollOffset);
    });

    [Fact]
    public void Old_lines_stay_at_their_frequency_when_the_radio_retunes() => Wpf.Run(() =>
    {
        var w = new RfWaterfall().Bare();
        w.Push(Wpf.Tone(60));
        w.CenterFrequency = 70;
        w.Push(Wpf.Tone(40));           // 60 Hz again
        var pixels = w.Render();
        Assert.Equal([40], Lit(pixels, 0));
        Assert.Equal([40], Lit(pixels, 1));
        Assert.Equal(w.EmptyColor, pixels[90, 1]);
        Assert.Equal(Colors.Black, pixels[90, 0]);
    });

    [Fact]
    public void Zoom_redraws_the_past() => Wpf.Run(() =>
    {
        var w = new RfWaterfall { Interpolate = false }.Bare();
        w.Push(Wpf.Tone(30));
        w.Render();
        w.ShowRange(25, 50);
        Assert.Equal([20, 21, 22, 23], Lit(w.Render(), 0));
    });

    [Fact]
    public void Speed_joins_spectra() => Wpf.Run(() =>
    {
        foreach (var (detector, level) in new[] { (Detector.Peak, 255), (Detector.Average, 26) })
        {
            var w = new RfWaterfall { LinesPerSecond = 10, LineDetector = detector }.Bare();
            // One in ten spectra has the burst.
            for (int i = 0; i < 1000; i++) w.Push(i % 10 == 5 ? Wpf.Tone(50) : Wpf.Tone(50, level: -100), 50, 100, Start.AddMilliseconds(i * 10));
            Assert.InRange(w.LineCount, 99, 101);
            Assert.InRange(w.Render()[50, 3].R, level - 2, Math.Min(255, level + 2));
        }
    });

    [Fact]
    public void Looking_back_stands_still_while_lines_come_in() => Wpf.Run(() =>
    {
        var w = new RfWaterfall { HistoryLines = 60 }.Bare();
        for (int i = 0; i < 40; i++) w.Push(Wpf.Tone(i));
        w.ScrollOffset = 10;
        Assert.Equal([29], Lit(w.Render(), 0));
        for (int i = 40; i < 50; i++) w.Push(Wpf.Tone(i));
        Assert.Equal(20, w.ScrollOffset);
        Assert.Equal([29], Lit(w.Render(), 0));
        w.ScrollOffset = 0;
        Assert.Equal([49], Lit(w.Render(), 0));
        w.ScrollOffset = 1000;
        Assert.Equal(49, w.ScrollOffset);
        for (int i = 50; i < 75; i++) w.Push(Wpf.Tone(i));
        Assert.Equal((60, 59), (w.LineCount, w.ScrollOffset));
        Assert.Equal([15], Lit(w.Render(), 0));
    });

    [Fact]
    public void Lines_have_times_and_survive_another_size_of_history() => Wpf.Run(() =>
    {
        var w = new RfWaterfall { LineHeight = 2 }.Bare();
        for (int i = 0; i < 30; i++) w.Push(Wpf.Tone(i), 50, 100, Start.AddSeconds(i));
        w.HistoryLines = 5;
        Assert.Equal(5, w.LineCount);
        Assert.Equal(Start.AddSeconds(27), w.TimeAt(5));
        Assert.Null(w.TimeAt(15));
        w.Push(Wpf.Tone(30), 50, 100, Start.AddSeconds(30));
        Assert.Equal([30], Lit(w.Render(), 1));
        Assert.Equal([29], Lit(w.Render(), 2));
        w.Clear();
        Assert.Equal(0, w.LineCount);
        Assert.Equal(w.EmptyColor, w.Render()[30, 0]);
    });

    [Fact]
    public void Colours_follow_the_level_scale() => Wpf.Run(() =>
    {
        var w = new RfWaterfall().Bare();
        w.Push(Wpf.Tone(10, level: -50));
        Assert.InRange(w.Render()[10, 0].R, 127, 129);
        w.ReferenceLevel = -50;
        Assert.Equal(255, w.Render()[10, 0].R);
        w.InvertPalette = true;
        Assert.Equal(0, w.Render()[10, 0].R);
    });
}
