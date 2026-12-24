namespace RadioLibrary.Tests;

public class SpectrumTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Log_averages_dB_and_power_averages_power() => Wpf.Run(() =>
    {
        foreach (var (mode, expected) in new[] { (AveragingMode.None, -20.0), (AveragingMode.Log, -10.0), (AveragingMode.Power, 10 * Math.Log10(0.505)) })
        {
            var s = new RfSpectrum { Averaging = mode, AverageCount = 2 };
            s.Push([0f]);
            s.Push([-20f]);
            Assert.Equal(expected, s.Trace[0], 3);
        }
    });

    [Fact]
    public void Hold_keeps_extremes_and_decays_by_time() => Wpf.Run(() =>
    {
        var s = new RfSpectrum { ShowMaxHold = true, ShowMinHold = true, MaxHoldDecay = 5 };
        s.Push([-10f], 0, 100, Start);
        s.Push([-50f], 0, 100, Start.AddSeconds(2));
        Assert.Equal((-20f, -50f), (s.MaxHold[0], s.MinHold[0]));
        s.Push([-60f], 1000, 100, Start.AddSeconds(3));     // retuned
        Assert.Equal((-60f, -60f), (s.MaxHold[0], s.MinHold[0]));
    });

    [Fact]
    public void Calibration_is_added() => Wpf.Run(() =>
    {
        var s = new RfSpectrum { LevelOffset = -30 };
        s.Push([-10f, float.NaN]);
        Assert.Equal([-40f, -300f], s.Trace.ToArray());
        s.IsPaused = true;
        s.Push([0f, 0f]);
        Assert.Equal(-40f, s.Trace[0]);
    });

    [Fact]
    public void Peaks_are_the_strongest_in_view_and_apart() => Wpf.Run(() =>
    {
        var s = new RfSpectrum().Bare();
        var levels = Wpf.Tone(20, level: -30);
        (levels[22], levels[60], levels[80]) = (-35, -20, -95);
        s.Push(levels);
        Assert.Equal([(60.5, -20f), (20.5, -30f)], s.FindPeaks(5, 5));
        s.ShowRange(0, 40);
        Assert.Equal([(20.5, -30f)], s.FindPeaks(5, 5));
    });

    [Fact]
    public void The_threshold_and_the_level_axis_can_be_dragged() => Wpf.Run(() =>
    {
        var s = new RfSpectrum { Threshold = -50 }.Bare(100);
        s.AxisWidth = 50;
        s.Sized(150, 100);
        s.Press(new(100, 51));
        s.Move(new(100, 70));
        s.Release();
        Assert.Equal(-70, s.Threshold, 6);
        Assert.True(double.IsNaN(s.TunedFrequency));
        s.Press(new(10, 50));
        s.Move(new(10, 60));
        s.Release();
        Assert.Equal(10, s.ReferenceLevel);
        s.Wheel(new(10, 50), 2, false);
        Assert.Equal(90, s.LevelRange);
    });

    [Fact]
    public void Crowded_bands_do_not_lift_the_noise_floor() => Wpf.Run(() =>
    {
        var s = new RfSpectrum();
        s.Push([.. Enumerable.Range(0, 1000).Select(i => i < 650 ? -40f : -90f)]);
        Assert.Equal(-90, s.NoiseFloor);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_line_is_drawn_at_its_level_with_any_brush(bool gradient) => Wpf.Run(() =>
    {
        var red = System.Windows.Media.Colors.Red;
        var s = new RfSpectrum { TraceStyle = TraceStyle.Filled, TraceThickness = 2, FillBrush = System.Windows.Media.Brushes.Blue }.Bare(100);
        s.TraceBrush = gradient ? new System.Windows.Media.LinearGradientBrush(red, red, 0) : System.Windows.Media.Brushes.Red;
        s.Push([.. Enumerable.Range(0, 100).Select(i => i < 50 ? -30f : -70f)]);
        var pixels = s.Render();
        foreach (var (x, y) in new[] { (20, 30), (80, 70) })
        {
            Assert.Equal(red, pixels[x, y]);
            Assert.Equal(red, pixels[x, y - 1]);
            Assert.Equal(System.Windows.Media.Colors.Blue, pixels[x, y + 3]);
            Assert.NotInRange(pixels[x, y - 4].R, 60, 255);
        }
        // The step between them is joined.
        Assert.Contains(Enumerable.Range(47, 6), x => pixels[x, 50].R > 100);
    });

    [Fact]
    public void The_trace_is_drawn_at_its_level_and_frequency() => Wpf.Run(() =>
    {
        var s = new RfSpectrum { TraceStyle = TraceStyle.Bars, BarWidth = 2 }.Bare(100);
        s.Push(Wpf.Tone(40, level: -50));
        var pixels = s.Render();
        var bar = ((System.Windows.Media.SolidColorBrush)s.TraceBrush!).Color;
        Assert.Equal(bar, pixels[40, 60]);
        Assert.NotEqual(bar, pixels[40, 45]);
        Assert.NotEqual(bar, pixels[44, 60]);
        Assert.Equal(-50, s.LevelAt(50), 6);
    });
}
