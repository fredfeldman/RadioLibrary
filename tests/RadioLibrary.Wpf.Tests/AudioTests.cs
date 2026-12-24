using RadioLibrary.Dsp;

namespace RadioLibrary.Tests;

public class AudioTests
{
    private static float[] Sine(double hz, double amplitude = 1, int count = 48000, int rate = 48000) =>
        [.. Enumerable.Range(0, count).Select(i => (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate)))];

    [Fact]
    public void A_full_scale_sine_is_0_dB_in_its_band_with_every_window() => Wpf.Run(() =>
    {
        foreach (var window in Enum.GetValues<FftWindow>())
        {
            // On a bin, so that Peak is exact too.
            double hz = 1000 * 4096 / 48000 * 48000 / 4096.0;
            foreach (var level in Enum.GetValues<BandLevel>())
            {
                var a = new AudioSpectrum { FftWindow = window, BandLevel = level };
                a.Push(Sine(hz));
                int band = a.BandEdges.ToList().FindIndex(b => hz >= b.Low && hz < b.High);
                Assert.Equal(0, a.LevelsOf(0)[band], 0.05f);
                Assert.True(a.LevelsOf(0)[band + 6] < -40);
            }
        }
    });

    [Fact]
    public void The_peak_is_found_between_the_bins() => Wpf.Run(() =>
    {
        var a = new AudioSpectrum();
        foreach (double hz in new[] { 440.0, 703.7, 2999.1 })
        {
            a.Clear();
            a.Push(Sine(hz, 0.1));
            Assert.Equal(hz, a.PeakFrequency, 0.5);
        }
        a.Clear();
        a.Push(new float[48000]);
        Assert.True(double.IsNaN(a.PeakFrequency));
    });

    [Fact]
    public void Third_octaves_are_the_standard_ones() => Wpf.Run(() =>
    {
        var bands = AudioAnalysis.Bands(AudioBands.ThirdOctave, 0, FrequencyScale.Logarithmic, 20, 20000);
        Assert.Equal(31, bands.Length);
        Assert.Equal(19.7, Math.Sqrt(bands[0].Low * bands[0].High), 1);
        for (int i = 1; i < bands.Length; i++) Assert.Equal(bands[i - 1].High, bands[i].Low, 6);
        Assert.Equal(10, AudioAnalysis.Bands(AudioBands.Octave, 0, FrequencyScale.Logarithmic, 20, 20000).Length);
    });

    [Theory]
    [InlineData(AudioWeighting.A, 100, -19.1)]
    [InlineData(AudioWeighting.A, 1000, 0)]
    [InlineData(AudioWeighting.A, 10000, -2.5)]
    [InlineData(AudioWeighting.C, 31.5, -3.0)]
    [InlineData(AudioWeighting.C, 8000, -3.0)]
    public void Weighting_follows_the_table_of_the_standard(AudioWeighting weighting, double hz, double dB) =>
        Assert.Equal(dB, AudioAnalysis.Weight(weighting, hz), 0.1);

    [Fact]
    public void Channels_are_told_apart_in_blocks_of_any_size() => Wpf.Run(() =>
    {
        var left = Sine(500);
        var right = Sine(4000);
        var stereo = left.Zip(right).SelectMany(p => new[] { p.First, p.Second }).ToArray();
        float Level(AudioChannels channels, int channel, double hz)
        {
            var a = new AudioSpectrum { Channels = channels };
            for (int i = 0; i < stereo.Length; i += 333) a.Push(stereo.AsSpan(i, Math.Min(333, stereo.Length - i)), 48000, 2);
            return a.LevelsOf(channel)[a.BandEdges.ToList().FindIndex(b => hz < b.High)];
        }
        Assert.Equal(0, Level(AudioChannels.Left, 0, 500), 0.1f);
        Assert.True(Level(AudioChannels.Left, 0, 4000) < -60);
        Assert.Equal(0, Level(AudioChannels.Right, 0, 4000), 0.1f);
        Assert.Equal(-6, Level(AudioChannels.Mix, 0, 500), 0.1f);
        Assert.Equal(0, Level(AudioChannels.Both, 1, 4000), 0.1f);
        Assert.True(Level(AudioChannels.Both, 1, 500) < -60);
    });

    [Fact]
    public void Levels_fall_and_peaks_wait() => Wpf.Run(() =>
    {
        var a = new AudioSpectrum { ReleaseTime = 0, PeakHoldTime = 500, PeakFall = 10, FftSize = 1024 };
        a.Push(Sine(1000));
        int band = a.BandEdges.ToList().FindIndex(b => 1000 < b.High);
        a.Push(new float[19200]);       // 0.4 s
        Assert.True(a.LevelsOf(0)[band] < -100);
        Assert.Equal(0, a.PeaksOf(0)[band], 0.1f);
        a.Push(new float[52800]);       // 1.5 s in all: one second of falling
        Assert.InRange(a.PeaksOf(0)[band], -11, -9);
    });

    [Fact]
    public void Sixteen_bits_and_a_new_rate() => Wpf.Run(() =>
    {
        var a = new AudioSpectrum();
        short[] sound = [.. Sine(1000, 0.5, 8000, 8000).Select(v => (short)(v * 32767))];
        a.Push(sound, 8000, 1);
        Assert.Equal(8000, a.SampleRate);
        Assert.Equal(1000, a.PeakFrequency, 0.5);
        Assert.True(a.BandEdges[^1].High <= 4500);
        Assert.Throws<ArgumentException>(() => a.FftSize = 1000);
    });

    [Fact]
    public void Everything_draws_at_every_size_and_with_every_option() => Wpf.Run(() =>
    {
        foreach (var (width, height) in new[] { (0, 0), (40, 20), (500, 300) })
        {
          foreach (AudioDisplay a in new AudioDisplay[] { new AudioSpectrum(), new AudioSpectrum3D() })
          {
            (a.ChannelCount, a.FilterLow, a.FilterHigh, a.ShowPeakFrequency) = (2, 300, 1e6, true);
            a.Markers = [new(700, "CW"), new(1e9, "Far")];
            a.Sized(width, height);
            var sound = Sine(1000, 0.5, 9600);
            foreach (var property in a.GetType().GetProperties().Where(p => p.PropertyType.IsEnum && p.CanWrite && typeof(AudioDisplay).IsAssignableFrom(p.DeclaringType)))
            {
                foreach (var value in Enum.GetValues(property.PropertyType))
                {
                    foreach (var style in Enum.GetValues<AudioStyle>())
                    {
                        property.SetValue(a, value);
                        if (a is AudioSpectrum flat) flat.DisplayStyle = style;
                        if (a is AudioSpectrum3D deep) deep.SurfaceStyle = (SurfaceStyle)(int)style;
                        a.Push(sound);
                        a.InvalidateVisual();
                        a.UpdateLayout();
                    }
                }
            }
            a.Push([float.NaN, float.PositiveInfinity]);
            a.Clear();
            a.InvalidateVisual();
            a.UpdateLayout();
          }
        }
    });

    [Fact]
    public void A_line_is_drawn_at_its_level() => Wpf.Run(() =>
    {
        var a = new AudioSpectrum
        {
            DisplayStyle = AudioStyle.Line, Bands = AudioBands.Even, BandCount = 10, FrequencyScale = FrequencyScale.Linear, Coloring = AudioColoring.Solid,
            BarBrush = System.Windows.Media.Brushes.Red, LineThickness = 2, ShowPeaks = false, ShowGrid = false, AxisWidth = 0, ShowFrequencyAxis = false,
            PlotMargin = new(0), LevelRange = 100, MinimumFrequency = 1, MaximumFrequency = 10001,
        };
        System.Windows.Media.VisualTreeHelper.SetRootDpi(a, new System.Windows.DpiScale(1, 1));
        a.Sized(100, 100);
        a.Push(Sine(4500, 0.1));
        // The very top is a point; a little below it the line is whole.
        Assert.Contains(Enumerable.Range(20, 6), y => a.Render()[45, y].R > 200);
        Assert.True(a.Render()[45, 12].R < 60);
        Assert.Equal(45, a.PositionOf(4501), 6);
    });

    [Theory]
    [InlineData(SurfaceStyle.Surface)]
    [InlineData(SurfaceStyle.Bars)]
    public void In_3D_a_tone_stands_at_its_frequency_and_goes_into_the_past(SurfaceStyle style) => Wpf.Run(() =>
    {
        var a = new AudioSpectrum3D { SurfaceStyle = style, DepthLines = 10, Tilt = 0.5, BackWidth = 0.5, ReleaseTime = 0, FftSize = 1024, FramesPerSecond = 10, ShowTimes = false };
        System.Windows.Media.VisualTreeHelper.SetRootDpi(a, new System.Windows.DpiScale(1, 1));
        a.Sized(400, 300);
        a.Push(Sine(1000, 1, 4800));
        a.Render();
        var plot = a.PlotArea;
        var front = a.Pick(new(a.PositionOf(1000), plot.Bottom - plot.Height * 0.8));
        Assert.Equal(0, front.Age);
        Assert.InRange(front.Frequency, 890, 1122);
        a.Push(new float[4800 * 9]);
        a.Render();
        Assert.Equal(10, a.LineCount);
        // Now it stands on the far edge, half as large.
        double part = (a.PositionOf(1000) - plot.Left) / plot.Width;
        var back = a.Pick(new(plot.Left + plot.Width * (0.25 + part / 2), plot.Bottom - plot.Height * 0.9));
        Assert.Equal(9, back.Age);
        Assert.InRange(back.Frequency, 890, 1122);
    });
}
