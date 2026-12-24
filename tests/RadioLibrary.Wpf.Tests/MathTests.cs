using System.ComponentModel;

namespace RadioLibrary.Tests;

public class MathTests
{
    [Theory]
    [InlineData(1024)]
    [InlineData(1023)]
    public void The_middle_bin_of_an_fft_is_centred_on_the_centre(int bins)
    {
        double start = SpectrumMath.FirstBinStart(100e6, 2e6, bins, BinAlignment.Centered), width = 2e6 / bins;
        Assert.Equal(100e6, start + (bins / 2 + 0.5) * width, 3);
    }

    [Fact]
    public void Peak_never_loses_a_narrow_signal()
    {
        for (int bin = 0; bin < 4096; bin += 7)
        {
            var columns = new float[333];
            SpectrumMath.Project(Wpf.Tone(bin, 4096), 0, 1, 0, 4096, columns, Detector.Peak, true);
            Assert.Equal(0, columns.Max());
            Assert.InRange(Array.IndexOf(columns, 0f), bin * 333 / 4096 - 1, bin * 333 / 4096 + 1);
        }
    }

    [Theory]
    [InlineData(Detector.Peak, 4)]
    [InlineData(Detector.Average, 2.5)]
    [InlineData(Detector.Minimum, 1)]
    [InlineData(Detector.Sample, 3)]
    public void Detectors(Detector detector, double expected)
    {
        var columns = new float[1];
        SpectrumMath.Project([1, 2, 3, 4], 0, 1, 0, 4, columns, detector, false);
        Assert.Equal(expected, columns[0]);
    }

    [Fact]
    public void Outside_the_data_is_nothing()
    {
        var columns = new float[6];
        SpectrumMath.Project([1, 2], 0, 1, -2, 6, columns, Detector.Peak, false);
        Assert.Equal([float.NegativeInfinity, float.NegativeInfinity, 1, 2, float.NegativeInfinity, float.NegativeInfinity], columns);
    }

    [Fact]
    public void Wide_bins_are_slopes_or_steps()
    {
        var columns = new float[8];
        SpectrumMath.Project([0, 4], 0, 1, 0, 2, columns, Detector.Peak, true);
        Assert.Equal([0, 0, 0.5f, 1.5f, 2.5f, 3.5f, 4, 4], columns);
        SpectrumMath.Project([0, 4], 0, 1, 0, 2, columns, Detector.Peak, false);
        Assert.Equal([0, 0, 0, 0, 4, 4, 4, 4], columns);
    }

    [Theory]
    [InlineData(0.3, 0.5)]
    [InlineData(1, 1)]
    [InlineData(1.1, 2)]
    [InlineData(6e5, 1e6)]
    public void Nice_steps(double atLeast, double step) => Assert.Equal(step, SpectrumMath.NiceStep(atLeast), 9);

    [Theory]
    [InlineData(98.3e6, 1e5, FrequencyUnit.MHz, "98.3")]
    [InlineData(14.2e6, 100, FrequencyUnit.KHz, "14200.0")]
    [InlineData(-0.0001, 1, FrequencyUnit.Hz, "0")]
    [InlineData(10.95e9, 5e7, FrequencyUnit.GHz, "10.95")]
    public void Frequencies_have_the_decimals_they_need(double hz, double step, FrequencyUnit unit, string text) =>
        Assert.Equal(text, SpectrumMath.Format(hz, step, unit));

    [Fact]
    public void Palettes_from_text()
    {
        var converter = TypeDescriptor.GetConverter(typeof(RfPalette));
        Assert.Same(RfPalette.Turbo, converter.ConvertFromInvariantString("turbo"));
        var own = (RfPalette)converter.ConvertFromInvariantString("Black, #FF0000, White")!;
        Assert.Equal(System.Windows.Media.Colors.Red, own.ColorAt(0.5));
        Assert.Throws<FormatException>(() => converter.ConvertFromInvariantString("Nothing"));
    }
}
