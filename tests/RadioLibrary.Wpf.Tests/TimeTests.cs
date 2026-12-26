using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioLibrary.Tests;

/// <summary>Moving through the past of a waterfall, and measuring in it.</summary>
public class TimeTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static int[] Lit(Color[,] pixels, int y) => [.. Enumerable.Range(0, pixels.GetLength(0)).Where(x => pixels[x, y] == Colors.White)];

    /// <summary>One line each tenth of a second, with a tone at the bin of its number.</summary>
    private static void Fill(RfDisplay w, int from, int to)
    {
        for (int i = from; i < to; i++) w.Push(Wpf.Tone(i % 100), 50, 100, Start.AddSeconds(i * 0.1));
    }

    private static RfWaterfall Plain(double height = 20) => new RfWaterfall { ShowState = false }.Bare(height);

    [Fact]
    public void Pause_stands_still_and_keeps_what_comes_in() => Wpf.Run(() =>
    {
        var w = Plain();
        Fill(w, 0, 40);
        w.Render();
        w.State = WaterfallState.Paused;
        Assert.Equal([39], Lit(w.Render(), 0));
        Fill(w, 40, 50);
        Assert.Equal((50, 10), (w.LineCount, w.ScrollOffset));
        Assert.Equal([39], Lit(w.Render(), 0));
        w.State = WaterfallState.Live;
        Assert.Equal(0, w.ScrollOffset);
        Assert.Equal([49], Lit(w.Render(), 0));
    });

    [Fact]
    public void Stop_receives_nothing_until_it_is_live_again() => Wpf.Run(() =>
    {
        var w = Plain();
        Fill(w, 0, 40);
        w.State = WaterfallState.Stopped;
        Fill(w, 40, 50);
        Assert.Equal(40, w.LineCount);
        w.ScrollOffset = 5;
        Assert.Equal(WaterfallState.Stopped, w.State);
        // Neither looking at the past nor playing it starts the receiver.
        w.State = WaterfallState.Review;
        Fill(w, 40, 50);
        Assert.Equal(40, w.LineCount);
        w.Advance(100);
        Assert.Equal((WaterfallState.Stopped, 0), (w.State, w.ScrollOffset));
        w.State = WaterfallState.Live;
        Fill(w, 40, 50);
        Assert.Equal([49], Lit(w.Render(), 0));
    });

    [Fact]
    public void Looking_back_pauses_and_coming_back_goes_live() => Wpf.Run(() =>
    {
        var w = Plain();
        Fill(w, 0, 40);
        w.ScrollOffset = 7;
        Assert.Equal(WaterfallState.Paused, w.State);
        w.ScrollOffset = 0;
        Assert.Equal(WaterfallState.Live, w.State);
        // A pause at the newest line is a pause all the same.
        w.Step(-1);
        w.Step(1);
        Assert.Equal((WaterfallState.Paused, 0), (w.State, w.ScrollOffset));
        w.ScrollToTime(Start.AddSeconds(2.05));
        Assert.Equal(Start.AddSeconds(2), w.ViewTime);
        w.Clear();
        Assert.Equal(WaterfallState.Paused, w.State);
    });

    [Theory]
    [InlineData(WaterfallDirection.NewestAtTop)]
    [InlineData(WaterfallDirection.NewestAtBottom)]
    public void Review_plays_the_past_at_its_speed(WaterfallDirection direction) => Wpf.Run(() =>
    {
        var w = Plain();
        w.Direction = direction;
        int first = direction == WaterfallDirection.NewestAtTop ? 0 : 19;
        Fill(w, 0, 60);
        w.State = WaterfallState.Review;
        // It begins with a full picture.
        Assert.Equal([19], Lit(w.Render(), first));
        w.Advance(0.501);
        Assert.Equal([24], Lit(w.Render(), first));
        w.ReviewSpeed = 2;
        w.Advance(0.501);
        var scrolled = w.Render();
        w.Gamma = 2;
        foreach (var pixels in new[] { scrolled, w.Render() })
            for (int age = 0; age < 20; age++) Assert.Equal([34 - age], Lit(pixels, Math.Abs(first - age)));
        // What comes in meanwhile is kept, and played too.
        Fill(w, 60, 70);
        Assert.Equal([34], Lit(w.Render(), first));
        w.Advance(1.7);
        Assert.Equal((WaterfallState.Review, 1), (w.State, w.ScrollOffset));
        w.Advance(0.1);
        Assert.Equal(WaterfallState.Live, w.State);

        w.ReviewLoop = true;
        w.State = WaterfallState.Review;
        w.Advance(1000);
        Assert.Equal((WaterfallState.Review, 50), (w.State, w.ScrollOffset));
    });

    [Fact]
    public void Review_cuts_long_pauses_short() => Wpf.Run(() =>
    {
        var w = Plain();
        w.Push(Wpf.Tone(1), 50, 100, Start);
        w.Push(Wpf.Tone(2), 50, 100, Start.AddHours(1));
        w.Push(Wpf.Tone(3), 50, 100, Start);            // the recording began again
        w.Push(Wpf.Tone(4), 50, 100, Start.AddSeconds(0.5));
        w.State = WaterfallState.Review;
        Assert.Equal(3, w.ScrollOffset);
        w.Advance(0.9);
        Assert.Equal(3, w.ScrollOffset);
        w.Advance(0.2);
        Assert.Equal(1, w.ScrollOffset);
        w.Advance(0.5);
        Assert.Equal(WaterfallState.Live, w.State);
    });

    [Fact]
    public void Keys_move_through_time() => Wpf.Run(() =>
    {
        var w = Plain();
        Fill(w, 0, 100);
        w.PressKey(Key.Space);
        Assert.Equal(WaterfallState.Paused, w.State);
        w.PressKey(Key.PageUp);
        Assert.Equal(15, w.ScrollOffset);
        w.PressKey(Key.Up);
        Assert.Equal(16, w.ScrollOffset);
        w.PressKey(Key.R);
        Assert.Equal(WaterfallState.Review, w.State);
        w.PressKey(Key.End);
        Assert.Equal((WaterfallState.Live, 0), (w.State, w.ScrollOffset));
        w.PressKey(Key.OemPlus, control: true);
        Assert.Equal(1.5, w.TimeZoom);
        w.PressKey(Key.Home, control: true);
        Assert.Equal(1, w.TimeZoom);
        Assert.False(w.PressKey(Key.Left));
    });

    // ── Time zoom ──

    [Fact]
    public void Time_can_be_stretched() => Wpf.Run(() =>
    {
        var w = Plain();
        Fill(w, 0, 40);
        w.TimeZoom = 4;
        var pixels = w.Render();
        for (int y = 0; y < 20; y++) Assert.Equal([39 - y / 4], Lit(pixels, y));
        Assert.Equal(Start.AddSeconds(3.7), w.TimeAt(9));
    });

    [Theory]
    [InlineData(WaterfallDirection.NewestAtTop)]
    [InlineData(WaterfallDirection.NewestAtBottom)]
    public void Squeezed_time_joins_lines_and_loses_none(WaterfallDirection direction) => Wpf.Run(() =>
    {
        var w = Plain();
        w.Direction = direction;
        w.TimeZoom = 0.25;
        // The first line has the number 1, so rows are 3 to 6, 7 to 10 and so on, by the number of the tone.
        Fill(w, 0, 20);
        w.Render();
        for (int last = 20; last < 75; last++)
        {
            Fill(w, last, last + 1);
            if (last % 7 != 0) continue;
            var scrolled = w.Render();
            w.Gamma = w.Gamma == 1 ? 2 : 1;
            foreach (var pixels in new[] { scrolled, w.Render() })
                for (int row = 0; row < 15; row++)
                {
                    int first = ((last + 1) / 4 - row) * 4 - 1;
                    Assert.Equal(Enumerable.Range(first, 4).Where(n => n >= 0 && n <= last), Lit(pixels, direction == WaterfallDirection.NewestAtTop ? row : 19 - row));
                }
        }
    });

    [Fact]
    public void Lines_that_share_a_row_follow_the_detector() => Wpf.Run(() =>
    {
        foreach (var (detector, level) in new[] { (Detector.Peak, 255), (Detector.Average, 64), (Detector.Minimum, 0) })
        {
            var w = Plain();
            w.Detector = detector;
            w.TimeZoom = 0.25;
            for (int i = 0; i < 40; i++) w.Push(i % 4 == 1 ? Wpf.Tone(50) : Wpf.Tone(50, level: -100), 50, 100, Start.AddSeconds(i));
            Assert.InRange(w.Render()[50, 4].R, level - 1, Math.Min(255, level + 1));
        }
    });

    [Fact]
    public void Zooming_time_keeps_the_line_under_the_mouse() => Wpf.Run(() =>
    {
        var w = Plain();
        w.AxisWidth = 50;
        w.Sized(150, 20);
        Fill(w, 0, 400);
        w.ScrollOffset = 100;
        w.Render();
        var before = w.TimeAt(10);
        w.TimeZoom = 1;
        for (int i = 0; i < 5; i++) w.Wheel(new(10, 10), 1, true);
        Assert.InRange(w.TimeZoom, 3, 3.1);
        Assert.InRange((w.TimeAt(10)!.Value - before!.Value).TotalSeconds, -0.11, 0.11);
        for (int i = 0; i < 12; i++) w.Wheel(new(10, 10), -1, true);
        Assert.InRange((w.TimeAt(10)!.Value - before.Value).TotalSeconds, -0.6, 0.6);
        // A live one stays live.
        w.State = WaterfallState.Live;
        w.Wheel(new(10, 10), 3, true);
        Assert.Equal(WaterfallState.Live, w.State);
    });

    [Fact]
    public void A_time_range_fills_the_view() => Wpf.Run(() =>
    {
        var w = Plain();
        Fill(w, 0, 400);
        w.ShowTimeRange(Start.AddSeconds(10), Start.AddSeconds(10.4));
        Assert.Equal((Start.AddSeconds(10.4), Start.AddSeconds(10)), (w.TimeAt(0), w.TimeAt(19.5)));
        w.ShowTimeRange(Start.AddSeconds(5), Start.AddSeconds(25));
        w.Render();
        Assert.Equal(Start.AddSeconds(25), w.TimeAt(0));
        Assert.True(w.TimeAt(19.5) <= Start.AddSeconds(6.5));
        // From before the first to after the last
        w.ShowTimeRange(Start.AddDays(-1), Start.AddDays(1));
        Assert.Equal(0, w.ScrollOffset);
    });

    [Fact]
    public void The_landscape_has_time_too() => Wpf.Run(() =>
    {
        var w = new RfWaterfall3D { DepthLines = 40 }.Bare(200);
        Fill(w, 0, 300);
        w.Render();
        foreach (double zoom in new[] { 0.1, 1, 8 })
        {
            w.TimeZoom = zoom;
            w.State = WaterfallState.Review;
            w.Advance(1.001);
            w.Render();
            w.State = WaterfallState.Paused;
            var time = w.ViewTime;
            Fill(w, 0, 5);
            Assert.Equal(time, w.ViewTime);
            foreach (var mode in Enum.GetValues<WaterfallMode>()) { w.Mode = mode; w.Render(); }
            w.Mode = WaterfallMode.Level;
            w.State = WaterfallState.Live;
        }
    });

    // ── What the colours tell ──

    [Fact]
    public void Above_noise_takes_out_changes_of_gain() => Wpf.Run(() =>
    {
        var w = Plain();
        w.Mode = WaterfallMode.AboveNoise;
        w.Push(Wpf.Tone(10, level: -50, floor: -90), 50, 100, Start);
        w.Push(Wpf.Tone(10, level: -20, floor: -60), 50, 100, Start.AddSeconds(1));
        var pixels = w.Render();
        Assert.Equal(pixels[10, 0], pixels[10, 1]);
        Assert.Equal((102, 0), (pixels[10, 0].R, pixels[50, 0].R));     // 40 of 100 dB
    });

    [Fact]
    public void Changes_hides_what_is_always_there() => Wpf.Run(() =>
    {
        var w = Plain();
        for (int i = 0; i < 100; i++)
        {
            var levels = Wpf.Tone(30, level: -10);
            if (i is > 90 and < 95) levels[60] = -50;
            w.Push(levels, 50, 100, Start.AddSeconds(i));
        }
        w.Mode = WaterfallMode.Changes;
        var pixels = w.Render();
        Assert.Equal((0, 128), (pixels[30, 6].R, pixels[60, 6].R));
        Assert.Equal(0, pixels[60, 2].R);
        // As new lines come in, what was a change becomes usual.
        for (int i = 100; i < 700; i++) w.Push(Wpf.Tone(60, level: -50), 50, 100, Start.AddSeconds(i));
        pixels = w.Render();
        Assert.Equal((0, 0), (pixels[30, 0].R, pixels[60, 0].R));
    });

    [Fact]
    public void Changes_shows_a_station_that_talks_most_of_the_time() => Wpf.Run(() =>
    {
        var w = Plain();
        for (int i = 0; i < 300; i++) w.Push(Wpf.Tone(30, level: i % 10 < 7 ? -50 : -100), 50, 100, Start.AddSeconds(i));
        w.Mode = WaterfallMode.Changes;
        var pixels = w.Render();
        Assert.Equal((0, 128), (pixels[30, 0].R, pixels[30, 5].R));
    });

    [Fact]
    public void Difference_compares_with_a_reference() => Wpf.Run(() =>
    {
        var w = Plain();
        Fill(w, 0, 0);
        for (int i = 0; i < 20; i++) w.Push(Wpf.Tone(30, level: -40), 50, 100, Start.AddSeconds(i));
        w.Mode = WaterfallMode.Difference;
        Assert.InRange(w.Render()[30, 0].R, 127, 128);
        var changed = Wpf.Tone(30, level: -60);
        changed[70] = -70;
        w.Push(changed, 50, 100, Start.AddSeconds(20));
        var pixels = w.Render();
        Assert.InRange(pixels[30, 0].R, 76, 77);        // 20 dB less
        Assert.InRange(pixels[70, 0].R, 203, 204);      // 30 dB more
        w.TakeReference();
        w.CenterFrequency = 60;                          // and it stays at its frequencies
        Assert.Equal(100, w.Render().GetLength(0));
    });

    // ── Measuring ──

    /// <summary>Noise at about -100 dB, and a signal where and when it is wanted.</summary>
    private static void Band(RfWaterfall w, int lines, Func<int, (int From, int To)?> signal, float level = -40)
    {
        var random = new Random(1);
        for (int i = 0; i < lines; i++)
        {
            var levels = new float[1000];
            for (int b = 0; b < levels.Length; b++) levels[b] = -100 + (float)(10 * Math.Log10(-Math.Log(1 - random.NextDouble()) + 1e-9));
            if (signal(i) is { } s) for (int b = s.From; b < s.To; b++) levels[b] = level;
            w.Push(levels, 50_000, 100_000, Start.AddSeconds(i * 0.05));
        }
    }

    [Fact]
    public void A_box_tells_width_and_bursts() => Wpf.Run(() =>
    {
        var w = Plain(200);
        // 3 kHz wide, on for 0.2 s of each second
        Band(w, 200, i => i % 20 is >= 5 and < 9 ? (400, 430) : null);
        var found = w.Measure(35_000, 50_000, Start, Start.AddSeconds(9.96))!;
        Assert.True(found.HasSignal);
        Assert.Equal(200, found.Lines);
        Assert.Equal(10, found.Duration.TotalSeconds, 0.01);
        Assert.Equal((-40, 10), (found.PeakLevel, found.Bursts));
        Assert.Equal(41_500, found.Center!.Value, 60.0);
        Assert.InRange(found.Bandwidth!.Value, 2900, 3100);
        Assert.Equal((0.2, 0.2, 1), (Math.Round(found.OnTime, 3), Math.Round(found.BurstLength!.Value, 3), Math.Round(found.BurstInterval!.Value, 3)));
        Assert.Contains("10 bursts, on 20 %", found.Describe());
        Assert.InRange(found.Noise, -108, -103);

        var empty = w.Measure(60_000, 80_000, Start, Start.AddSeconds(9.96))!;
        Assert.False(empty.HasSignal);
        Assert.Contains("No signal", empty.Describe());
        Assert.Null(w.Measure(60_000, 80_000, Start.AddDays(1), Start.AddDays(2)));
        Assert.Null(w.Measurement);
    });

    [Fact]
    public void A_weak_signal_is_told_from_noise() => Wpf.Run(() =>
    {
        var w = Plain(200);
        Band(w, 400, i => i % 40 < 20 ? (400, 420) : null, -86);
        var found = w.Measure(35_000, 50_000, Start, Start.AddSeconds(100))!;
        Assert.True(found.HasSignal);
        Assert.InRange(found.OnTime, 0.49, 0.53);
        Assert.InRange(found.Center!.Value, 40_900, 41_100);
        for (int start = 0; start < 90_000; start += 10_000)
            if (start != 40_000) Assert.False(w.Measure(start, start + 10_000, Start, Start.AddSeconds(100))!.HasSignal);
    });

    [Fact]
    public void A_box_tells_drift() => Wpf.Run(() =>
    {
        var w = Plain(200);
        Band(w, 100, i => (300 + i, 303 + i));          // 100 Hz in 0.05 s
        var found = w.Measure(20_000, 50_000, Start, Start.AddSeconds(5))!;
        Assert.InRange(found.Drift!.Value, 1950, 2050);
        Assert.Equal((1, 1.0), (found.Bursts, found.OnTime));
        Assert.Contains("Drift +", found.Describe());
    });

    [Fact]
    public void A_box_is_drawn_with_the_mouse_and_moves_with_its_lines() => Wpf.Run(() =>
    {
        var w = Plain(100);
        w.MeasureOnDrag = true;
        w.TunedFrequency = 5;
        Fill(w, 0, 90);
        int told = 0;
        w.MeasurementChanged += (_, _) => told++;
        Assert.True(w.Press(new(20, 60)));
        Fill(w, 90, 95);                                // the picture moves on under the mouse
        w.Move(new(60, 45));
        w.Release();
        var found = w.Measurement!;
        Assert.Equal((20, 60, 1), (found.StartFrequency, found.StopFrequency, told));
        Assert.Equal((Start.AddSeconds(2.9), Start.AddSeconds(5.0)), (found.Begin, found.End));
        Fill(w, 95, 99);
        w.Render();
        Assert.Same(found, w.Measurement);
        w.ZoomToMeasurement();
        Assert.Equal((20.0, 40.0), (w.ViewStart, w.ViewSpan));
        Assert.Equal(Start.AddSeconds(4.9), w.ViewTime);
        // A click takes it away, and does not tune.
        w.Press(new(20, 60));
        w.Release();
        Assert.Null(w.Measurement);
        Assert.Equal(5, w.TunedFrequency);
    });

    [Fact]
    public void Traces_and_badge_draw_in_every_state() => Wpf.Run(() =>
    {
        var w = new RfWaterfall { ShowTimeTrace = true, ShowSpectrumTrace = true }.Bare(200).Sized(400, 200);
        w.Render();
        Fill(w, 0, 300);
        w.TunedFrequency = 50;
        w.PassbandLow = -5;
        w.PassbandHigh = 5;
        w.Measure(20, 60, Start, Start.AddSeconds(100));
        foreach (var state in new[] { WaterfallState.Paused, WaterfallState.Stopped, WaterfallState.Review, WaterfallState.Live })
            foreach (double zoom in new[] { 0.1, 1, 10 })
            {
                (w.State, w.TimeZoom) = (state, zoom);
                w.Move(new(100, 50));
                w.Render();
            }
        w.HistoryLines = 3;
        w.Render();
        w.Clear();
        w.Render();
    });

    [Fact]
    public void The_bar_follows_the_waterfall_and_moves_it() => Wpf.Run(() =>
    {
        var w = Plain();
        var bar = new WaterfallBar();
        Assert.False(bar.IsEnabled);
        bar.Waterfall = w;
        bar.Sized(1200, 60);
        Fill(w, 0, 50);
        Assert.Equal((49, 49), (bar.Place.Maximum, bar.Place.Value));
        Assert.True(bar.LiveButton.IsChecked);
        bar.Place.Value = 39;
        Assert.Equal((WaterfallState.Paused, 10), (w.State, w.ScrollOffset));
        Assert.True(bar.PauseButton.IsChecked);
        Assert.Equal("-1.0 s", bar.PlaceText.Text);
        bar.StopButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal(WaterfallState.Stopped, w.State);
        bar.LongerButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal((2, "×2"), (w.TimeZoom, bar.ZoomText.Text));
        bar.ModeList.SelectedIndex = 3;
        Assert.Equal((WaterfallMode.Difference, Visibility.Visible), (w.Mode, bar.ReferenceButton.Visibility));
        w.ReviewSpeed = 4;
        Assert.Equal("×4", bar.SpeedList.SelectedItem);
        w.ReviewSpeed = 3;                               // not in the list
        Assert.Equal((-1, 3), (bar.SpeedList.SelectedIndex, w.ReviewSpeed));
        bar.Waterfall = new RfWaterfall3D();
        Assert.Equal(Visibility.Collapsed, bar.MeasurePart.Visibility);
        Fill(w, 50, 60);
        Assert.Equal(0, bar.Place.Maximum);
    });
}
