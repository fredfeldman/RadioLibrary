using System.Numerics;
using RadioLibrary.Demo;

namespace RadioLibrary.Dsp.Tests;

public class AnalyzerTests
{
    /// <summary>A signal at a place, so much over the noise within a bandwidth.</summary>
    private static float[] Receive(SignalKind kind, int rate, double symbols, double shift, double width, double offset, int seed, double decibels = 18)
    {
        var signal = SimulatedSignals.Make(kind, rate, 1, symbols, shift, seed);
        double power = kind == SignalKind.Noise ? 1 : signal.Average(z => z.Magnitude * z.Magnitude);
        return SimulatedSignals.Send(signal, rate, offset, 0.01, 0.01 * Math.Sqrt(power / Math.Pow(10, decibels / 10) / width * rate / 2), seed);
    }

    [Theory]
    [InlineData(SignalKind.Carrier, DemodMode.Cw, 48000, 0, 0, 100)]
    [InlineData(SignalKind.Am, DemodMode.Am, 48000, 0, 0, 5600)]
    [InlineData(SignalKind.Dsb, DemodMode.Dsb, 48000, 0, 0, 5600)]
    [InlineData(SignalKind.Usb, DemodMode.Usb, 48000, 0, 0, 2500)]
    [InlineData(SignalKind.Lsb, DemodMode.Lsb, 48000, 0, 0, 2500)]
    [InlineData(SignalKind.Nfm, DemodMode.Nfm, 96000, 0, 5000, 16000)]
    [InlineData(SignalKind.Wfm, DemodMode.Wfm, 240000, 0, 0, 180000)]
    [InlineData(SignalKind.Cw, DemodMode.Cw, 48000, 16.7, 0, 100)]
    [InlineData(SignalKind.Ook, DemodMode.Am, 48000, 300, 0, 600)]
    [InlineData(SignalKind.Ook, DemodMode.Am, 96000, 4800, 0, 9600)]
    [InlineData(SignalKind.Fsk2, DemodMode.Digu, 48000, 45.45, 170, 300)]
    [InlineData(SignalKind.Fsk2, DemodMode.Digu, 48000, 50, 850, 1000)]
    [InlineData(SignalKind.Fsk2, DemodMode.Nfm, 240000, 9600, 9600, 20000)]
    [InlineData(SignalKind.Fsk4, DemodMode.Nfm, 48000, 4800, 1296, 8000)]
    [InlineData(SignalKind.Msk, DemodMode.Nfm, 96000, 9600, 0, 10000)]
    [InlineData(SignalKind.Bpsk, DemodMode.Digu, 48000, 1200, 0, 1600)]
    [InlineData(SignalKind.Qpsk, DemodMode.Digu, 48000, 2000, 0, 2700)]
    [InlineData(SignalKind.Pi4Qpsk, DemodMode.Raw, 96000, 18000, 0, 24300)]
    [InlineData(SignalKind.Psk8, DemodMode.Raw, 96000, 20000, 0, 27000)]
    [InlineData(SignalKind.Qam, DemodMode.Raw, 96000, 9600, 0, 13000)]
    public void Knows_a_signal_and_how_to_receive_it(SignalKind kind, DemodMode mode, int rate, double symbols, double shift, double width)
    {
        double offset = kind == SignalKind.Wfm ? 0 : rate * 0.13;
        for (int seed = 1; seed <= 3; seed++)
        {
            var report = new SignalAnalyzer(rate).Analyze(Receive(kind, rate, symbols, shift, width, offset, seed), offset);
            Assert.Equal(kind, report.Kind);
            Assert.Equal(mode, report.Demodulator);
            Assert.InRange(report.Confidence, 0.5, 1);
            Assert.InRange(report.SignalToNoise, 13, 35);
            if (symbols > 0) Assert.InRange(report.SymbolRate!.Value, symbols * 0.99, symbols * 1.01);
            if (kind is SignalKind.Fsk2 or SignalKind.Fsk4) Assert.InRange(report.Shift!.Value, shift * 0.93, shift * 1.07);
            // The settings go into a receiver as they are, and the signal lies within its filter.
            var settings = new Receiver(rate, 48000, report.Settings).Settings;
            double from = settings.Offset + settings.FilterLow, to = settings.Offset + settings.FilterHigh;
            Assert.True(from < report.Offset && to > report.Offset, $"{from:0} to {to:0} Hz for a signal at {report.Offset:0} Hz");
            if (kind is SignalKind.Usb or SignalKind.Lsb) Assert.Equal(offset, settings.Offset);
        }
    }

    [Fact]
    public void Says_so_when_there_is_nothing()
    {
        for (int seed = 1; seed <= 5; seed++)
        {
            var report = new SignalAnalyzer(48000).Analyze(Receive(SignalKind.Noise, 48000, 0, 0, 48000, 0, seed, 0));
            Assert.Equal(SignalKind.Noise, report.Kind);
            Assert.Null(report.Settings);
        }
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(12000)]
    public void Says_so_when_it_does_not_know(double width)
    {
        // A piece of the band full of hiss, as from many carriers at once
        const int size = 65536, rate = 48000;
        for (int seed = 1; seed <= 3; seed++)
        {
            var random = new Random(seed);
            var hiss = new Complex[size];
            for (int n = 0; n < size; n++)
                if (Math.Abs(n < size / 2 ? n : n - size) * (double)rate / size < width / 2) hiss[n] = Complex.FromPolarCoordinates(random.NextDouble(), 2 * Math.PI * random.NextDouble());
            new Fft(size).Transform(hiss);
            double loud = Math.Sqrt(hiss.Average(z => z.Magnitude * z.Magnitude));
            var report = new SignalAnalyzer(rate).Analyze(SimulatedSignals.Send([.. hiss.Select(z => z / loud)], rate, 0, 0.01, 0.0005, seed));
            Assert.Equal(SignalKind.Unknown, report.Kind);
            Assert.Null(report.Demodulator);
            Assert.True(report.Confidence < 0.5);
        }
    }

    [Fact]
    public void Looks_only_at_the_signal_that_is_tuned()
    {
        var both = Receive(SignalKind.Fsk2, 96000, 1200, 1200, 2600, 15000, 1);
        var other = Receive(SignalKind.Qpsk, 96000, 2400, 0, 3200, -12000, 2);
        for (int n = 0; n < both.Length; n++) both[n] += 3 * other[n];
        var analyzer = new SignalAnalyzer(96000);
        Assert.Equal(SignalKind.Fsk2, analyzer.Analyze(both, 15300).Kind);
        Assert.Equal(SignalKind.Qpsk, analyzer.Analyze(both, -11800).Kind);
        Assert.Equal(SignalKind.Noise, analyzer.Analyze(both, 35000).Kind);
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(new float[3001]));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(new float[3000]));
    }

    [Fact]
    public void Finds_its_way_in_a_crowded_band()
    {
        // The band of the demo: nine strong signals, 40 to 50 dB over the noise
        var band = new SimulatedBand();
        var analyzer = new SignalAnalyzer(SimulatedBand.Rate);
        for (int second = 0; second < 3; second++)
        {
            var iq = band.Next(1);
            foreach (var (hz, kind, symbols, _) in SimulatedBand.Data)
            {
                var report = analyzer.Analyze(iq, hz + 150);
                Assert.Equal((hz, kind), (hz, report.Kind));
                Assert.InRange(report.SymbolRate!.Value, symbols * 0.99, symbols * 1.01);
                Assert.InRange(report.Offset, hz - 60, hz + 60);
            }
            // Not the last: it plays only tones above 1 kHz, which stand apart like stations of their own.
            foreach (var (hz, mode) in SimulatedBand.Stations.SkipLast(1))
                if (mode is DemodMode.Am or DemodMode.Nfm or DemodMode.Cw) Assert.Equal((hz, mode), (hz, analyzer.Analyze(iq, hz + 100).Demodulator));
        }
    }
}
