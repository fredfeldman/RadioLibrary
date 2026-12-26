using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RadioLibrary.Dsp;

namespace RadioLibrary.Tests;

public class TuningDialTests
{
    private static TuningDial Dial(double hz = 14_074_000) => new TuningDial { Frequency = hz }.Sized(500, 100);

    private static void Type(TuningDial dial, string text)
    {
        foreach (char c in text) dial.Type(c.ToString());
    }

    [Theory]
    [InlineData("14.074", 14_074_000)]
    [InlineData("14,074", 14_074_000)]
    [InlineData("14.074.050", 14_074_050)]
    [InlineData("7074k", 7_074_000)]
    [InlineData("7074 kHz", 7_074_000)]
    [InlineData("1.2969G", 1_296_900_000)]
    [InlineData("475000h", 475_000)]
    [InlineData("475000 Hz", 475_000)]
    [InlineData("145", 145_000_000)]
    [InlineData("", double.NaN)]
    [InlineData(".", double.NaN)]
    [InlineData("12x", double.NaN)]
    [InlineData("-5", double.NaN)]
    public void Reads_what_people_type(string text, double hz) => Assert.Equal(hz, TuningDial.Parse(text), 3);

    [Fact]
    public void A_digit_carries_and_stops_at_the_ends() => Wpf.Run(() =>
    {
        var dial = Dial(14_999_950);
        dial.Turn(2, 1);
        Assert.Equal(15_000_050, dial.Frequency);
        dial.Turn(8, -1);
        Assert.Equal(15_000_050, dial.Frequency);
        dial.Turn(9, 9);
        Assert.Equal(9_015_000_050, dial.Frequency);
        dial.Turn(9, 1);
        Assert.Equal(9_015_000_050, dial.Frequency);
    });

    [Fact]
    public void Clicks_turn_the_digit_they_hit() => Wpf.Run(() =>
    {
        var dial = Dial();
        for (int digit = 0; digit < dial.Digits; digit++)
        {
            var rect = dial.DigitRect(digit);
            double x = rect.Left + rect.Width / 2;
            dial.Frequency = 5_555_555_555;
            Assert.True(dial.Press(new(x, rect.Top + 3), false));
            Assert.Equal(5_555_555_555 + Math.Pow(10, digit), dial.Frequency);
            dial.Press(new(x, rect.Bottom - 3), false);
            Assert.Equal(5_555_555_555, dial.Frequency);
        }
        var kilo = dial.DigitRect(3);
        dial.Press(new(kilo.Left + 3, kilo.Top + 3), true);
        Assert.Equal(5_555_550_000, dial.Frequency);
    });

    [Fact]
    public void Steps_land_on_multiples() => Wpf.Run(() =>
    {
        var dial = Dial(14_074_130);
        dial.Step(1);
        Assert.Equal(14_074_130, dial.Frequency);
        dial.TuningStep = 500;
        dial.Step(1);
        Assert.Equal(14_074_500, dial.Frequency);
        dial.Step(-2);
        Assert.Equal(14_073_500, dial.Frequency);
        dial.Frequency = 14_074_130;
        dial.Step(-1);
        Assert.Equal(14_074_000, dial.Frequency);
        dial.TuningStep = 8333.333;
        dial.Frequency = 0;
        for (int i = 0; i < 300; i++) dial.Step(1);
        Assert.Equal(300 * 8333.333, dial.Frequency, 0.001);
    });

    [Fact]
    public void Typing_sets_it_or_leaves_it() => Wpf.Run(() =>
    {
        var dial = Dial();
        Type(dial, "7.1");
        Assert.Equal(14_074_000, dial.Frequency);
        dial.Press(Key.Enter);
        Assert.Equal(7_100_000, dial.Frequency);
        Type(dial, "3573k");
        Assert.Equal(3_573_000, dial.Frequency);
        Type(dial, "99");
        dial.Press(Key.Escape);
        dial.Press(Key.Enter);
        Assert.Equal(3_573_000, dial.Frequency);
        Type(dial, "105");
        dial.Press(Key.Back);
        dial.Press(Key.Enter);
        Assert.Equal(10_000_000, dial.Frequency);
        // Outside the limits it is no slip to put right, but another frequency.
        dial.MaximumFrequency = 30e6;
        Type(dial, "145");
        dial.Press(Key.Enter);
        Assert.Equal(10_000_000, dial.Frequency);
        Assert.False(dial.Type("k"));
    });

    [Fact]
    public void Limits_and_lock_hold_the_user_but_not_the_radio() => Wpf.Run(() =>
    {
        var dial = Dial();
        (dial.MinimumFrequency, dial.MaximumFrequency) = (14e6, 14.35e6);
        dial.Turn(6, 1);
        Assert.Equal(14.35e6, dial.Frequency);
        dial.IsLocked = true;
        dial.Turn(3, -1);
        dial.TuningStep = 100;
        dial.Step(-1);
        Assert.False(dial.Type("7"));
        Assert.Equal(14.35e6, dial.Frequency);
        dial.Frequency = 50e6;
        Assert.Equal(50e6, dial.Frequency);
    });

    [Fact]
    public void The_offset_is_only_shown() => Wpf.Run(() =>
    {
        var dial = Dial(739_550_000);
        dial.FrequencyOffset = 9_750_000_000;
        dial.Digits = 11;
        dial.Turn(3, 1);
        Assert.Equal(739_551_000, dial.Frequency);
        Type(dial, "10.4898g");
        Assert.Equal(739_800_000, dial.Frequency);
    });

    [Fact]
    public void The_two_VFOs_keep_their_frequencies() => Wpf.Run(() =>
    {
        var dial = Dial();
        int changes = 0;
        dial.ActiveVfoChanged += (_, _) => changes++;
        dial.SwitchVfo();
        Assert.Equal((Vfo.B, 14_074_000.0), (dial.ActiveVfo, dial.Frequency));
        dial.Frequency = 7_074_000;
        Assert.Equal((14_074_000.0, 7_074_000.0), (dial.FrequencyA, dial.FrequencyB));
        dial.SwitchVfo();
        Assert.Equal(14_074_000, dial.Frequency);
        dial.FrequencyB = 1;
        Assert.Equal(14_074_000, dial.Frequency);
        dial.FrequencyA = 2;
        Assert.Equal(2, dial.Frequency);
        dial.CopyVfo();
        Assert.Equal(2, dial.FrequencyB);
        Assert.Equal(2, changes);
    });

    [Fact]
    public void Bound_to_a_display_both_follow() => Wpf.Run(() =>
    {
        var display = new RfSpectrum().Bare();
        var dial = new TuningDial().Sized(500, 100);
        dial.SetBinding(TuningDial.FrequencyProperty, new Binding(nameof(RfDisplay.TunedFrequency)) { Source = display });
        dial.Render();      // dashes
        display.TunedFrequency = 40;
        dial.Turn(0, 2);
        Assert.Equal(42, display.TunedFrequency);
        dial.SwitchVfo();
        dial.Turn(1, 1);
        dial.SwitchVfo();
        Assert.Equal((42, 52), (display.TunedFrequency, dial.FrequencyB));
        display.TunedFrequency = 7;
        Assert.Equal(7, dial.FrequencyA);
    });

    /// <summary>WPF hands the text colour of a window down, and black on black is hard to read.</summary>
    [Fact]
    public void Is_bright_inside_a_window_with_black_text() => Wpf.Run(() =>
    {
        foreach (Control control in new Control[] { new TuningDial { Frequency = 5e9 }, new SignalMeter { Level = -80 } })
        {
            var border = new ContentControl { Foreground = Brushes.Black, FontSize = 12, Content = control }.Sized(500, 100);
            var pixels = border.Render();
            Assert.Contains(pixels.Cast<Color>(), c => c.R > 170 && c.G > 170 && c.B > 170);
        }
    });
}

public class SignalMeterTests
{
    [Theory]
    [InlineData(-73, "S9")]
    [InlineData(-79, "S8")]
    [InlineData(-121, "S1")]
    [InlineData(-160, "S0")]
    [InlineData(-53, "S9+20 dB")]
    [InlineData(double.NaN, "---")]
    [InlineData(double.NegativeInfinity, "---")]
    public void Says_S_units(double dbm, string text) => Wpf.Run(() => Assert.Equal(text, new SignalMeter { Level = dbm - 10, LevelOffset = 10 }.ValueText));

    [Fact]
    public void Says_the_other_units() => Wpf.Run(() =>
    {
        var meter = new SignalMeter { Level = -83.4, Unit = MeterUnit.Dbm };
        Assert.Equal("-83 dBm", meter.ValueText);
        meter.Unit = MeterUnit.Snr;
        Assert.Equal("---", meter.ValueText);
        meter.NoiseFloor = -100;
        meter.LevelOffset = 50;
        Assert.Equal("17 dB", meter.ValueText);
        (meter.IsTransmitting, meter.Power) = (true, 50);
        Assert.Equal("50 W", meter.ValueText);
        meter.Swr = 1.32;
        Assert.Equal("50 W  SWR 1.3", meter.ValueText);
        meter.Swr = double.PositiveInfinity;
        Assert.Equal("50 W  SWR \u221e", meter.ValueText);
    });

    [Fact]
    public void Scales_rise_from_0_to_1()
    {
        Assert.Equal((0, 0.6, 1), (MeterScale.SPart(-54), MeterScale.SPart(0), MeterScale.SPart(60)));
        Assert.Equal((0, 1.0 / 3, 0.5, 1), (MeterScale.SwrPart(1), MeterScale.SwrPart(2), MeterScale.SwrPart(3), MeterScale.SwrPart(double.PositiveInfinity)));
        Assert.Equal(0.5, MeterScale.PowerPart(25, 100));
        foreach (var ticks in new[] { MeterScale.STicks(), MeterScale.SwrTicks(), MeterScale.PowerTicks(5), MeterScale.LinearTicks(-130, -10), MeterScale.LinearTicks(0, 0.7) })
        {
            var parts = ticks.Select(t => t.Part).ToArray();
            Assert.Equal(parts.Order(), parts);
            Assert.All(parts, p => Assert.InRange(p, 0, 1));
            Assert.True(ticks.Count(t => t.Label is not null) >= 3);
        }
        Assert.Contains(MeterScale.LinearTicks(-130, -10), t => t.Label == "-100");
        Assert.Empty(MeterScale.LinearTicks(5, 5));
    }

    [Fact]
    public void Rises_fast_falls_slowly_and_holds_the_peak() => Wpf.Run(() =>
    {
        var meter = new SignalMeter { Level = -73 };
        for (int i = 0; i < 10; i++) meter.Advance(0.033);
        Assert.Equal(0.6, meter.Position, 2);
        meter.Level = -200;
        meter.Advance(0.033);
        Assert.InRange(meter.Position, 0.45, 0.58);
        for (int i = 0; i < 27; i++) meter.Advance(0.033);
        Assert.InRange(meter.Position, 0, 0.05);
        Assert.Equal(0.6, meter.Peak, 2);
        for (int i = 0; i < 60; i++) meter.Advance(0.033);
        Assert.Equal((0, 0), (meter.Position, meter.Peak));
    });

    [Fact]
    public void The_peak_of_the_signal_is_not_a_peak_of_power() => Wpf.Run(() =>
    {
        var meter = new SignalMeter { Level = -13 };
        for (int i = 0; i < 20; i++) meter.Advance(0.033);
        meter.IsTransmitting = true;
        Assert.Equal((0, 0), (meter.Position, meter.Peak));
        meter.ClearPeak();
        Assert.Equal(0, meter.Peak);
    });

    [Theory]
    [InlineData(MeterStyle.Bar, 260, 60)]
    [InlineData(MeterStyle.Needle, 220, 120)]
    [InlineData(MeterStyle.Needle, 600, 60)]
    [InlineData(MeterStyle.Bar, 30, 12)]
    [InlineData(MeterStyle.Needle, 5, 5)]
    public void Draws_at_any_size(MeterStyle style, double width, double height) => Wpf.Run(() =>
    {
        foreach (var unit in Enum.GetValues<MeterUnit>())
            foreach (bool transmits in new[] { false, true })
            {
                var meter = new SignalMeter { MeterStyle = style, Unit = unit, IsTransmitting = transmits, Level = -60, NoiseFloor = -90, Power = 60, Swr = 2 }.Sized(width, height);
                meter.Advance(0.2);
                meter.Render();
            }
    });
}

public class ReceiverBarTests
{
    private static ToggleButton ButtonOf(ReceiverBar bar, string text)
    {
        return Find(bar).First(b => (string)b.Content == text);
        static IEnumerable<ToggleButton> Find(DependencyObject at) =>
            LogicalTreeHelper.GetChildren(at).OfType<DependencyObject>().SelectMany(c => c is ToggleButton b ? [b] : Find(c));
    }

    private static void Click(ReceiverBar bar, string text)
    {
        var button = ButtonOf(bar, text);
        button.IsChecked = !(button.IsChecked == true);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    [Fact]
    public void Each_mode_keeps_its_filter() => Wpf.Run(() =>
    {
        var bar = new ReceiverBar { Settings = ReceiverSettings.For(DemodMode.Usb) with { Offset = 1234, Squelch = -70 } };
        int changes = 0;
        bar.SettingsChanged += (_, _) => changes++;
        Click(bar, "1.8k");
        Click(bar, "Slow");
        Click(bar, "LSB");
        Assert.Equal(ReceiverSettings.For(DemodMode.Lsb) with { Offset = 1234, Squelch = -70 }, bar.Settings);
        bar.Settings = bar.Settings with { Offset = 99 };
        Click(bar, "USB");
        Assert.Equal((200, 2000, 2000, 99, -70), (bar.Settings.FilterLow, bar.Settings.FilterHigh, bar.Settings.AgcDecay, bar.Settings.Offset, bar.Settings.Squelch));
        Assert.Equal(4, changes);
    });

    [Fact]
    public void Every_button_gives_settings_that_a_receiver_takes() => Wpf.Run(() =>
    {
        var bar = new ReceiverBar();
        var receiver = new Receiver(400000);
        foreach (var mode in Enum.GetValues<DemodMode>())
        {
            bar.ChooseMode(mode);
            Assert.Equal(mode, bar.Settings.Mode);
            var usual = ReceiverSettings.For(mode);
            int count = 0;
            foreach (ToggleButton b in ((Panel)bar.FindName("WidthButtons")).Children)
            {
                b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                receiver.Settings = bar.Settings;
                receiver.Process(new float[8000]);
                Assert.True(b.IsChecked);
                Assert.Equal((double)b.Tag, bar.Settings.FilterHigh - bar.Settings.FilterLow, 6);
                if (bar.Settings == usual) count++;
            }
            // The usual width has a button, and it changes nothing else.
            Assert.Equal(mode, count == 1 ? mode : (DemodMode)(-1));
        }
    });

    [Fact]
    public void A_dragged_filter_has_no_button() => Wpf.Run(() =>
    {
        var bar = new ReceiverBar { Settings = ReceiverSettings.For(DemodMode.Usb) };
        Assert.True(ButtonOf(bar, "2.6k").IsChecked);
        bar.Settings = bar.Settings with { FilterHigh = 2500 };
        Assert.All(((Panel)bar.FindName("WidthButtons")).Children.OfType<ToggleButton>(), b => Assert.False(b.IsChecked));
        Assert.Equal("Filter 2.3 kHz", ((TextBlock)bar.FindName("Width_")).Text);
        bar.Settings = ReceiverSettings.For(DemodMode.Cw);
        Assert.Equal("Filter 500 Hz", ((TextBlock)bar.FindName("Width_")).Text);
    });

    [Fact]
    public void Squelch_goes_off_and_comes_back_as_it_was() => Wpf.Run(() =>
    {
        var bar = new ReceiverBar { SquelchMinimum = -100, SquelchMaximum = -20 };
        Assert.True(double.IsNaN(bar.Settings.Squelch));
        Click(bar, "Squelch");
        Assert.Equal(-60, bar.Settings.Squelch);
        ((Slider)bar.FindName("SquelchSlider")).Value = -45.4;
        Assert.Equal(-45, bar.Settings.Squelch);
        Click(bar, "Squelch");
        Assert.True(double.IsNaN(bar.Settings.Squelch));
        Click(bar, "Squelch");
        Assert.Equal(-45, bar.Settings.Squelch);
        // One from the program outside the slider stays what it is.
        bar.Settings = bar.Settings with { Squelch = -140 };
        Assert.Equal(-140, bar.Settings.Squelch);
    });

    [Fact]
    public void Shows_only_the_modes_asked_for() => Wpf.Run(() =>
    {
        var bar = new ReceiverBar { Modes = [DemodMode.Nfm, DemodMode.Am] }.Sized(600, 100);
        Assert.Equal(["NFM", "AM"], ((Panel)bar.FindName("ModeButtons")).Children.OfType<ToggleButton>().Select(b => (string)b.Content));
        bar.SettingsFor = mode => ReceiverSettings.For(mode) with { DeEmphasis = 50 };
        Click(bar, "AM");
        Assert.Equal(50, bar.Settings.DeEmphasis);
    });
}
