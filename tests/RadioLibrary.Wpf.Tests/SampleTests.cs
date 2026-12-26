using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using RadioLibrary.Dsp;

namespace RadioLibrary.Tests;

public class SampleTests
{
    private const int Rate = 48000;

    private static float[] Sine(double hz, double seconds, double loud = 0.5, double phase = 0) =>
        [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(n => (float)(loud * Math.Sin(2 * Math.PI * hz * n / Rate + phase)))];

    /// <summary>All plot and nothing else.</summary>
    private static T Bare<T>(T display, double width, double height) where T : SampleDisplay
    {
        VisualTreeHelper.SetRootDpi(display, new DpiScale(1, 1));
        (display.PlotMargin, display.ShowGrid, display.ShowReadout) = (new(0), false, false);
        return display.Sized(width, height);
    }

    private static IEnumerable<int> Lit(Color[,] pixels, int x, Func<Color, int> of, int least = 120) => Enumerable.Range(0, pixels.GetLength(1)).Where(y => of(pixels[x, y]) > least);

    [Theory]
    [InlineData(ScopeTrigger.Rising, 1)]
    [InlineData(ScopeTrigger.Falling, -1)]
    public void The_trigger_makes_a_tone_stand_still(ScopeTrigger trigger, int sign) => Wpf.Run(() =>
    {
        // 1 kHz with 10 ms: ten periods of 40 pixels, from 0 upwards at a quarter
        var scope = Bare(new Oscilloscope { TimeSpan = 10, Range = 1, Trigger = trigger, TriggerPosition = 0.25 }, 400, 100);
        for (int n = 0; n < 7; n++)
        {
            scope.Push(Sine(1000, 0.0333, phase: n));
            var pixels = scope.Render();
            Assert.Equal(50, Lit(pixels, 100, c => c.G).Average(), 6.0);
            Assert.Equal(50 - 25 * sign, Lit(pixels, 110, c => c.G).Average(), 2.0);
            Assert.Equal(50 + 25 * sign, Lit(pixels, 130, c => c.G).Average(), 2.0);
            Assert.Equal(50 - 25 * sign, Lit(pixels, 390, c => c.G).Average(), 2.0);
        }
    });

    [Fact]
    public void A_scope_without_a_trigger_goes_on_by_itself() => Wpf.Run(() =>
    {
        var scope = Bare(new Oscilloscope { TriggerLevel = 0.9, TimeSpan = 5, Range = 1 }, 200, 100);
        scope.Push(Sine(1000, 0.05));
        Assert.Equal(0, scope.Shown.Length);
        scope.Push(Sine(1000, 0.1));
        Assert.NotEqual(0, scope.Shown.Length);
        scope.Clear();
        Assert.Equal(0, scope.Shown.Length);
    });

    [Fact]
    public void A_scope_shows_two_channels_and_finds_its_scale() => Wpf.Run(() =>
    {
        var scope = Bare(new Oscilloscope { TimeSpan = 10, TraceBrush = Brushes.Red, RightBrush = Brushes.Blue }, 200, 100);
        var stereo = new float[2 * Rate / 10];
        for (int n = 0; n < stereo.Length; n += 2) (stereo[n], stereo[n + 1]) = (0.01f, -0.02f);
        // In odd pieces: a block may end between left and right.
        for (int at = 0; at < stereo.Length; at += 333) scope.Push(stereo.AsSpan(at, Math.Min(333, stereo.Length - at)), Rate, 2);
        scope.Push(stereo, Rate, 2);
        Assert.Equal(0.02, scope.Scale, 6);
        var pixels = scope.Render();
        Assert.Equal(24.5, Lit(pixels, 100, c => c.R).Average(), 1.0);
        Assert.True(Lit(pixels, 100, c => c.B).Min() > 95);
    });

    [Fact]
    public void Long_and_short_sweeps_show_the_whole_height() => Wpf.Run(() =>
    {
        foreach (double span in new[] { 0.01, 0.2, 100, 2000 })
        {
            var scope = Bare(new Oscilloscope { TimeSpan = span, Range = 1, Trigger = ScopeTrigger.None }, 200, 100);
            scope.Push(Sine(1000, 5));
            var pixels = scope.Render();
            if (span < 1) continue;
            Assert.All(Enumerable.Range(0, 200), x => Assert.InRange(Lit(pixels, x, c => c.G, 60).Max() - Lit(pixels, x, c => c.G, 60).Min(), 45, 54));
        }
    });

    [Fact]
    public void Points_lie_where_they_should() => Wpf.Run(() =>
    {
        var display = Bare(new ConstellationDisplay { Range = 2, PointSize = 4 }, 300, 200);
        Assert.Equal(new Rect(50, 0, 200, 200), display.PlotArea);
        display.Push([1, 1, 1]);
        display.Push([-0.5f]);
        var pixels = display.Render();
        Assert.True(pixels[200, 50].G > 60 && pixels[200, 125].G > 60);
        Assert.True(pixels[100, 50].G < 30 && pixels[200, 75].G < 30);
        Assert.True(double.IsNaN(display.ErrorRatio));
        display.Clear();
        Assert.True(display.Render()[200, 50].G < 30);
    });

    [Fact]
    public void The_constellation_tells_how_good_the_signal_is() => Wpf.Run(() =>
    {
        var random = new Random(1);
        foreach (var kind in Enum.GetValues<SignalKind>())
        {
            var display = new ConstellationDisplay { Modulation = kind }.Sized(200, 200);
            if (!SymbolTracker.HasPoints(kind)) { display.Push([1, 1]); display.Render(); Assert.True(double.IsNaN(display.ErrorRatio)); continue; }
            var points = SymbolTracker.Points(kind);
            Assert.Equal(1, points.Average(p => p.Magnitude * p.Magnitude), 6);
            var symbols = new float[2000];
            for (int n = 0; n < symbols.Length; n += 2)
            {
                var p = points[random.Next(points.Count)];
                // 0.05 to each side, in both directions
                (symbols[n], symbols[n + 1]) = ((float)p.Real + (random.Next(2) * 2 - 1) * 0.05f, (float)p.Imaginary + (random.Next(2) * 2 - 1) * 0.05f);
            }
            display.Push(symbols);
            Assert.Equal(-10 * Math.Log10(0.005), display.ErrorRatio, 0.01);
            display.Render();
        }
    });

    /// <summary>Data with two levels and soft edges, as FSK gives.</summary>
    private static float[] Data(double symbolRate, double seconds, double shift)
    {
        var random = new Random(2);
        var bits = Enumerable.Range(0, (int)(seconds * symbolRate) + 5).Select(_ => random.Next(2) * 2 - 1).ToArray();
        return [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(n =>
        {
            double at = n * symbolRate / Rate + shift;
            int symbol = (int)at;
            // The edge takes four tenths of a symbol.
            double t = Math.Clamp((at - symbol) / 0.4, 0, 1);
            return (float)(0.3 * (bits[symbol] + (bits[symbol + 1] - bits[symbol]) * (0.5 - 0.5 * Math.Cos(Math.PI * t))));
        })];
    }

    [Theory]
    [InlineData(1200, 0, 2)]
    [InlineData(1200.5, 0.4, 2)]
    [InlineData(9600, 0.7, 2)]
    [InlineData(4800, 0.3, 3)]
    [InlineData(4800, 0.3, 1)]
    public void The_eye_is_open_in_the_middle(double symbolRate, double shift, int symbols) => Wpf.Run(() =>
    {
        var eye = Bare(new EyeDiagram { SymbolRate = Math.Round(symbolRate / 100) * 100, Symbols = symbols, TraceCount = 60 }, 300, 100);
        var data = Data(symbolRate, 1, shift);
        for (int at = 0; at < data.Length; at += 1601) eye.Push(data.AsSpan(at, Math.Min(1601, data.Length - at)));
        Assert.Equal(60, eye.Traces);
        Assert.True(eye.Opening > 0.9, $"{eye.Opening:0.00}");
        var pixels = eye.Render();
        // Nothing in the eye, and something above and below
        Assert.All(Enumerable.Range(30, 40), y => Assert.True(pixels[150, y].B < 60, $"{y} {pixels[150, y]}"));
        Assert.Contains(Enumerable.Range(0, 20), y => pixels[150, y].B > 120);
        Assert.Contains(Enumerable.Range(80, 20), y => pixels[150, y].B > 120);
    });

    [Fact]
    public void An_eye_with_too_few_samples_says_so() => Wpf.Run(() =>
    {
        var eye = new EyeDiagram { SymbolRate = 20000 }.Sized(300, 100);
        eye.Push(Sine(1000, 0.1));
        eye.Render();
        Assert.Equal(0, eye.Traces);
        eye.SymbolRate = 1000;
        eye.Push(Sine(500, 0.3));
        Assert.NotEqual(0, eye.Traces);
    });

    [Fact]
    public void One_feed_drives_them_all() => Wpf.Run(() =>
    {
        var feed = new AudioFeed();
        var scope = new Oscilloscope { Feed = feed, Trigger = ScopeTrigger.None };
        var spectrum = new AudioSpectrum { Feed = feed, FftSize = 1024 };
        feed.Push(Sine(1000, 0.1), Rate, 1);
        Assert.NotEqual(0, scope.Shown.Length);
        Assert.Equal(1000, spectrum.PeakFrequency, 5.0);
        scope.Clear();
        feed.Push([.. Sine(1000, 0.1).Select(v => (short)(v * 32767))], Rate, 1);
        Assert.Equal(0.5, scope.Shown.ToArray().Max(), 0.02);
        scope.Clear();
        scope.IsPaused = true;
        feed.Push(Sine(1000, 0.1));
        Assert.Equal(0, scope.Shown.Length);
        (scope.IsPaused, scope.Feed) = (false, null);
        feed.Push(Sine(1000, 0.1));
        Assert.Equal(0, scope.Shown.Length);
    });

    [Fact]
    public void They_draw_at_any_size() => Wpf.Run(() =>
    {
        foreach (var (w, h) in new[] { (0, 0), (5, 5), (13, 200), (900, 20) })
            foreach (SampleDisplay d in new SampleDisplay[] { new Oscilloscope(), new EyeDiagram(), new ConstellationDisplay { Range = double.NaN, Modulation = SignalKind.Qam } })
            {
                d.Sized(w, h);
                d.Push(Sine(700, 0.5));
                d.Push([float.NaN, float.PositiveInfinity, 1e30f, -1e30f]);
                d.Push(Sine(700, 0.5));
                d.InvalidateVisual();
                d.UpdateLayout();
            }
    });
}

public class ReceiverBarNoiseTests
{
    private static void Click(ReceiverBar bar, string name)
    {
        var button = (ToggleButton)bar.FindName(name);
        button.IsChecked = button.IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    [Fact]
    public void The_buttons_against_noise_stay_with_the_listener() => Wpf.Run(() =>
    {
        var bar = new ReceiverBar { Settings = ReceiverSettings.For(DemodMode.Usb), BlankerLevel = 18, ReductionStrength = 0.4 };
        foreach (string name in new[] { "BlankerButton", "ReductionButton", "NotchButton" }) Click(bar, name);
        bar.ChooseMode(DemodMode.Am);
        Assert.Equal((18, 0.4, true), (bar.Settings.NoiseBlanker, bar.Settings.NoiseReduction, bar.Settings.AutoNotch));
        Assert.True(((ToggleButton)bar.FindName("NotchButton")).IsEnabled);
        bar.ChooseMode(DemodMode.Cw);
        Assert.False(((ToggleButton)bar.FindName("NotchButton")).IsEnabled);
        Click(bar, "BlankerButton");
        Assert.True(double.IsNaN(bar.Settings.NoiseBlanker));
        // Also in a mode that was left with it
        bar.ChooseMode(DemodMode.Usb);
        Assert.True(double.IsNaN(bar.Settings.NoiseBlanker));
    });

    [Fact]
    public void Tones_can_be_chosen_with_NFM() => Wpf.Run(() =>
    {
        var bar = new ReceiverBar { Settings = ReceiverSettings.For(DemodMode.Usb) };
        var part = (FrameworkElement)bar.FindName("TonePart");
        var list = (ComboBox)bar.FindName("ToneList");
        int changes = 0;
        bar.SettingsChanged += (_, _) => changes++;
        Assert.Equal(Visibility.Collapsed, part.Visibility);
        bar.ChooseMode(DemodMode.Nfm);
        Assert.Equal((Visibility.Visible, "Off"), (part.Visibility, (string)list.SelectedItem));
        list.SelectedItem = SubTone.Ctcss(100);
        Assert.Equal((SubTone.Ctcss(100), 2), (bar.Settings.ToneSquelch, changes));
        bar.Settings = bar.Settings with { ToneSquelch = SubTone.Dcs(23) };
        Assert.Equal((SubTone.Dcs(23), 2), ((SubTone)list.SelectedItem, changes));
        list.SelectedIndex = 0;
        Assert.Null(bar.Settings.ToneSquelch);
        bar.ShowToneSquelch = false;
        Assert.Equal(Visibility.Collapsed, part.Visibility);
    });
}
