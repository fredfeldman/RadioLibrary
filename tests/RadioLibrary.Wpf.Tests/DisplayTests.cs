using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioLibrary.Tests;

public class DisplayTests
{
    [Fact]
    public void Zoom_keeps_the_frequency_under_the_mouse() => Wpf.Run(() =>
    {
        var s = new RfSpectrum().Bare();
        s.ZoomBy(4, 80);
        Assert.Equal(4, s.Zoom);
        Assert.Equal(80, s.PositionOf(80), 6);
        Assert.Equal(80, s.FrequencyAt(80), 6);
    });

    [Fact]
    public void The_view_stays_inside_the_span() => Wpf.Run(() =>
    {
        var s = new RfSpectrum().Bare();
        s.PanOffset = 40;
        Assert.Equal(0, s.PanOffset);
        s.Zoom = 2;
        s.PanOffset = 40;
        Assert.Equal(25, s.PanOffset);
        s.Zoom = 1e9;
        Assert.Equal(s.MaxZoom, s.Zoom);
        s.ShowRange(10, 30);
        Assert.Equal((10.0, 20.0), (Math.Round(s.ViewStart, 6), Math.Round(s.ViewSpan, 6)));
    });

    [Fact]
    public void Clicks_tune_in_steps_of_the_frequency_shown() => Wpf.Run(() =>
    {
        var s = new RfSpectrum { TuningStep = 10, FrequencyOffset = 3 }.Bare();
        s.Click(41);
        Assert.Equal(37, s.TunedFrequency);     // shown as 40
        s.FrequencyClick += (_, e) => e.Handled = true;
        s.Click(80);
        Assert.Equal(37, s.TunedFrequency);
    });

    [Fact]
    public void Linked_displays_move_as_one_both_ways() => Wpf.Run(() =>
    {
        var s = new RfSpectrum().Bare();
        var w = new RfWaterfall { AxisWidth = 7, SyncWith = s };
        w.Sized(107, 20);
        Assert.Equal(100, w.Span);
        Assert.Equal(7, w.AxisWidth);
        s.ZoomBy(4, 20);
        Assert.Equal((s.Zoom, s.ViewStart), (w.Zoom, w.ViewStart));
        w.ZoomBy(2, 30);
        Assert.Equal(8, s.Zoom);
        Assert.Equal(w.ViewStart, s.ViewStart, 6);
        w.Click(25);
        Assert.Equal(25, s.TunedFrequency);
        w.SyncWith = null;
        s.Zoom = 1;
        Assert.Equal(7, w.AxisWidth);
        Assert.Equal(2e6, w.Span);
    });

    [Theory]
    [InlineData(DragAction.None, 50, 0, 10)]
    [InlineData(DragAction.Pan, 50, -10, 10)]
    [InlineData(DragAction.Tune, 50, 0, 60)]
    [InlineData(DragAction.Retune, 40, 0, 10)]
    public void Dragging(DragAction action, double center, double pan, double tuned) => Wpf.Run(() =>
    {
        var s = new RfSpectrum { DragAction = action, TunedFrequency = 10 }.Bare();
        s.Zoom = 2;
        s.ClickToTune = false;
        s.Press(new(50, 10));       // 50 Hz, and two pixels are one
        s.Move(new(70, 10));
        s.Release();
        Assert.Equal((center, pan, tuned), (s.CenterFrequency, s.PanOffset, s.TunedFrequency));
    });

    [Fact]
    public void Clicks_wheel_and_passband() => Wpf.Run(() =>
    {
        var s = new RfSpectrum { PassbandLow = -10, PassbandHigh = 10, TuningStep = 5 }.Bare();
        s.Press(new(51, 10));
        s.Release();
        Assert.Equal(50, s.TunedFrequency);
        s.Press(new(60, 10));
        s.Move(new(75, 10));
        s.Release();
        Assert.Equal((-10.0, 25.0, 50.0), (s.PassbandLow, s.PassbandHigh, s.TunedFrequency));
        Assert.True(s.Wheel(new(20, 10), 1, true));
        Assert.Equal((55.0, 1.0), (s.TunedFrequency, s.Zoom));
        s.Wheel(new(20, 10), 1, false);
        Assert.Equal(1.25, s.Zoom);
        Assert.Equal(20, s.CursorFrequency = s.FrequencyAt(20), 6);
        s.WheelAction = WheelAction.None;
        Assert.False(s.Wheel(new(20, 10), 1, false));
    });

    [Fact]
    public void Bad_values_are_refused() => Wpf.Run(() =>
    {
        var s = new RfSpectrum();
        Assert.Throws<ArgumentException>(() => s.Span = 0);
        Assert.Throws<ArgumentException>(() => s.LevelRange = double.NaN);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Push([1f], 0, -1));
        Assert.Throws<ArgumentException>(() => s.SyncWith = s);
    });

    [Fact]
    public void Spectra_from_another_thread_arrive_in_order() => Wpf.Run(() =>
    {
        var s = new RfSpectrum().Bare();
        var w = new RfWaterfall().Bare();
        var feed = new RfFeed();
        s.Feed = w.Feed = feed;
        var thread = new Thread(() => { for (int i = 0; i < 100; i++) feed.Push(Wpf.Tone(i)); });
        thread.Start();
        thread.Join();
        s.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(100, w.LineCount);
        Assert.Equal(0, s.Trace[99]);
        s.Feed = null;
        feed.Push(Wpf.Tone(1));
        Assert.Equal(0, s.Trace[99]);
        Assert.Equal(101, w.LineCount);
    });

    [Fact]
    public void A_flood_drops_the_oldest() => Wpf.Run(() =>
    {
        var w = new RfWaterfall().Bare();
        var thread = new Thread(() => { for (int i = 0; i < 300; i++) w.Push(Wpf.Tone(1)); });
        thread.Start();
        thread.Join();
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal((256, 44L), (w.LineCount, w.DroppedFrames));
    });

    [Fact]
    public void A_feed_does_not_keep_displays_alive() => Wpf.Run(() =>
    {
        var feed = new RfFeed();
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference Make(RfFeed feed) => new(new RfSpectrum { Feed = feed });
        var display = Make(feed);
        for (int i = 0; i < 5 && display.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Assert.False(display.IsAlive);
        feed.Push([1f]);
    });

    [Fact]
    public void Auto_level_follows_the_noise() => Wpf.Run(() =>
    {
        var s = new RfSpectrum { AutoLevel = true, AutoLevelMargin = 10 }.Bare();
        s.LevelRange = 60;
        s.Push(Wpf.Tone(5, floor: -90));
        Assert.Equal(-90, s.NoiseFloor);
        Assert.Equal(-40, s.ReferenceLevel);
    });

    [Fact]
    public void Everything_draws_at_every_size_and_with_every_option() => Wpf.Run(() =>
    {
        foreach (var size in new[] { new Size(0, 0), new Size(30, 12), new Size(500, 300) })
        {
            foreach (RfDisplay d in new RfDisplay[] { new RfSpectrum(), new RfWaterfall(), new RfWaterfall3D() })
            {
                d.TunedFrequency = 100e6; d.PassbandLow = -1e5; d.PassbandHigh = 1e5; d.CursorFrequency = 100.2e6; d.ShowCenterLine = true; d.ShowGrid = true;
                var markers = new ObservableCollection<RfMarker> { new(100.1e6, "A"), new(99.9e6, "B", Brushes.Red) };
                d.Markers = markers;
                d.Bands = [new(99.5e6, 100e6, "Band")];
                d.Sized(size.Width, size.Height);
                foreach (var property in d.GetType().GetProperties().Where(p => p.PropertyType.IsEnum && p.CanWrite && typeof(RfDisplay).IsAssignableFrom(p.DeclaringType)))
                {
                    foreach (var value in Enum.GetValues(property.PropertyType))
                    {
                        property.SetValue(d, value);
                        d.Push(Wpf.Tone(40, 1000));
                        d.Push(Wpf.Tone(41, 1000));
                        d.InvalidateVisual();
                        d.UpdateLayout();
                    }
                }
                d.Push([float.NaN, float.NegativeInfinity, float.PositiveInfinity]);
                markers.Add(new(100.3e6, "C"));
                d.InvalidateVisual();
                d.UpdateLayout();
                d.Clear();
                d.InvalidateVisual();
                d.UpdateLayout();
            }
        }
    });

    [Fact]
    public void The_xaml_in_the_readme_loads() => Wpf.Run(() =>
    {
        // The namespace is found only in a loaded assembly.
        _ = typeof(RfSpectrum).Assembly.GetTypes();
        string text = File.ReadAllText(Path.Combine(Root(), "README.md"));
        var blocks = System.Text.RegularExpressions.Regex.Matches(text, "```xml\\s*(.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.NotEmpty(blocks);
        foreach (System.Text.RegularExpressions.Match block in blocks)
        {
            XamlReader.Parse("<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" "
                + "xmlns:radio=\"urn:radiolibrary:wpf\">" + block.Groups[1].Value + "</Grid>");
        }
    });

    private static string Root()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "RadioLibrary.slnx"))) folder = Path.GetDirectoryName(folder);
        return folder!;
    }
}
