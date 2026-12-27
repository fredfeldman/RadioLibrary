using System.Windows.Media;

namespace RadioLibrary.Tests;

public class FlattenNoiseTests
{
    private const int Bins = 2048;
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Noise at -90 dB with a shape, and signals; x goes from -1 to 1.</summary>
    private static float[] Noise(Random random, Func<double, double> shape, Func<double, double>? signal = null)
    {
        var levels = new float[Bins];
        for (int i = 0; i < Bins; i++)
        {
            double x = 2.0 * i / Bins - 1, power = Math.Pow(10, (-90 + shape(x)) / 10) + Math.Pow(10, (signal?.Invoke(x) ?? -200) / 10);
            levels[i] = (float)(10 * Math.Log10(power * -Math.Log(1 - random.NextDouble()) + 1e-20));
        }
        return levels;
    }

    private static NoiseShape Found(Func<double, double> shape, Func<double, double>? signal = null)
    {
        var random = new Random(1);
        var found = new NoiseShape();
        for (int i = 0; i < 40; i++) found.Add(Noise(random, shape, signal), 0.05);
        return found;
    }

    public static TheoryData<string> Shapes => ["even", "tilt", "smile", "hill", "filter"];

    private static double Shape(string name, double x) => name switch
    {
        "tilt" => 8 * x,
        "smile" => 15 * x * x,
        "hill" => 8 * Math.Cos(x * Math.PI),
        "filter" => -30 * Math.Pow(Math.Max(0, Math.Abs(x) - 0.8) / 0.2, 2),
        _ => 0,
    };

    /// <summary>How uneven the noise is after it was levelled, in dB from the highest to the lowest place.</summary>
    private static double Left(NoiseShape found, string name)
    {
        var rest = Enumerable.Range(0, 99).Select(i => (i + 1) / 50.0 - 1).Select(x => Shape(name, x) - found.At((x + 1) / 2 * Bins)).ToList();
        return rest.Max() - rest.Min();
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Uneven_noise_comes_out_level(string name) => Assert.InRange(Left(Found(x => Shape(name, x)), name), 0, 2.5);

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Signals_are_not_taken_for_noise(string name)
    {
        // A narrow one, one of a tenth of the span, and one at the end. Nobody can tell how far a filter falls below that.
        var found = Found(x => Shape(name, x), x => Math.Abs(x + 0.5) < 0.01 || Math.Abs(x - 0.3) < 0.1 || x > 0.95 && name != "filter" ? -40 : -200);
        Assert.InRange(Left(found, name), 0, 4);
    }

    [Fact]
    public void Empty_ends_and_few_bins_do_no_harm()
    {
        var found = Found(x => Math.Abs(x) > 0.9 ? -300 : 0);
        Assert.InRange(found.At(Bins / 2), -1.5, 1.5);
        Assert.InRange(found.At(0), -40, -38.5);
        found.Add([1, 2, 3], 1);
        Assert.Equal(0, found.At(1));
    }

    private static RfSpectrum Tilted()
    {
        var s = new RfSpectrum { TraceBrush = Brushes.White, TraceStyle = TraceStyle.Line, Detector = Detector.Average }.Bare(200);
        var random = new Random(1);
        for (int i = 0; i < 40; i++) s.Push(Noise(random, x => 10 * x, x => Math.Abs(x - 0.6) < 0.01 ? -30 : -200), 50, 100, Start.AddSeconds(i * 0.05));
        return s;
    }

    private static double Height(Color[,] pixels, int from, int to) =>
        Enumerable.Range(from, to - from).Average(x => Enumerable.Range(0, 200).Where(y => pixels[x, y].R > 128).DefaultIfEmpty(200).Average());

    [Fact]
    public void Only_the_picture_changes() => Wpf.Run(() =>
    {
        var s = Tilted();
        var trace = s.Trace.ToArray();
        var peak = s.FindPeaks(1, 5)[0];
        double floor = s.NoiseFloor;
        var before = s.Render();
        Assert.InRange(Height(before, 5, 20) - Height(before, 85, 98), 25, 40);

        // Also for a spectrum that stands still
        s.IsPaused = true;
        s.FlattenNoise = true;
        var after = s.Render();
        Assert.InRange(Height(after, 5, 20) - Height(after, 85, 98), -6, 6);
        Assert.Equal(trace, s.Trace.ToArray());
        Assert.Equal((peak, floor), (s.FindPeaks(1, 5)[0], s.NoiseFloor));

        s.FlattenNoise = false;
        Assert.Equal(before, s.Render());
    });

    [Fact]
    public void Every_style_and_view_draws() => Wpf.Run(() =>
    {
        var s = Tilted();
        s.FlattenNoise = s.ShowMaxHold = s.ShowMinHold = s.ShowNoiseFloor = true;
        s.PeakLabelCount = 3;
        foreach (var style in Enum.GetValues<TraceStyle>())
        {
            s.TraceStyle = style;
            foreach (double zoom in new[] { 1, 50.0 })
            {
                s.Zoom = zoom;
                s.Move(new(50, 50));
                s.Push(Noise(new(2), x => 10 * x), 50 + zoom, 100, Start.AddSeconds(3));
                s.Render();
            }
        }
        s.Push([-10f, -20f], 50, 100, Start.AddSeconds(4));
        s.Render();
        s.Clear();
        s.Render();
    });
}
