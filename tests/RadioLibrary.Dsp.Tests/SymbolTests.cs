using System.Numerics;
using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

public class SymbolTests
{
    /// <summary>Random symbols, through the filter of a transmitter.</summary>
    internal static float[] Send(SignalKind kind, int rate, double symbolRate, double seconds, double offset, double noiseDb, double rollOff = 0.35)
    {
        var random = new Random(6);
        var points = SymbolTracker.Points(kind);
        var symbols = Enumerable.Range(0, (int)(seconds * symbolRate) + 20)
            .Select(n => kind == SignalKind.Pi4Qpsk ? points[2 * random.Next(4) + n % 2] : points[random.Next(points.Count)]).ToArray();
        // Noise in the bandwidth of the symbols, so that this is what the filter lets through.
        double noise = 0.1 * Math.Sqrt(Math.Pow(10, -noiseDb / 10) * rate / symbolRate / 2);
        var iq = new float[(int)(seconds * rate) * 2];
        for (int n = 0; n < iq.Length / 2; n++)
        {
            double at = n * symbolRate / rate;
            Complex z = 0;
            for (int k = Math.Max(0, (int)at - 6); k <= (int)at + 7 && k < symbols.Length; k++) z += symbols[k] * Shape(at - k, rollOff);
            z *= Complex.FromPolarCoordinates(0.1, 2 * Math.PI * offset * n / rate + 1);
            (iq[2 * n], iq[2 * n + 1]) = ((float)(z.Real + noise * Gauss(random)), (float)(z.Imaginary + noise * Gauss(random)));
        }
        return iq;
    }

    private static double Shape(double t, double a)
    {
        double x = 4 * a * t;
        if (Math.Abs(t) < 1e-9) return 1 - a + 4 * a / Math.PI;
        if (Math.Abs(Math.Abs(x) - 1) < 1e-6) return a / Math.Sqrt(2) * ((1 + 2 / Math.PI) * Math.Sin(Math.PI / (4 * a)) + (1 - 2 / Math.PI) * Math.Cos(Math.PI / (4 * a)));
        return (Math.Sin(Math.PI * t * (1 - a)) + x * Math.Cos(Math.PI * t * (1 + a))) / (Math.PI * t * (1 - x * x));
    }

    [Theory]
    [InlineData(SignalKind.Bpsk, 1200, 90, 15)]
    [InlineData(SignalKind.Qpsk, 2400, -150, 20)]
    [InlineData(SignalKind.Qpsk, 9600, 300, 15)]
    [InlineData(SignalKind.Pi4Qpsk, 9000, 200, 20)]
    [InlineData(SignalKind.Psk8, 4800, 60, 22)]
    [InlineData(SignalKind.Qam, 4800, -100, 25)]
    public void Symbols_come_to_their_places(SignalKind kind, double symbolRate, double offset, double noiseDb)
    {
        var tracker = new SymbolTracker(48000, symbolRate, kind);
        var iq = Send(kind, 48000, symbolRate * 1.0005, 3000 / symbolRate, offset, noiseDb);
        int count = 0;
        for (int at = 0; at < iq.Length; at += 1000) count += tracker.Process(iq.AsSpan(at, Math.Min(1000, iq.Length - at))).Length / 2;
        Assert.True(tracker.IsLocked, $"{tracker.ErrorRatio:0.0} dB");
        Assert.InRange(tracker.ErrorRatio, noiseDb - 3, noiseDb + 2);
        Assert.Equal(offset, tracker.CarrierOffset, symbolRate * 0.003);
        Assert.InRange(count, 2970, 3010);
    }

    /// <summary>In one long block too.</summary>
    [Fact]
    public void Another_carrier_is_found_again()
    {
        var tracker = new SymbolTracker(48000, 2400, SignalKind.Qpsk);
        tracker.Process(Send(SignalKind.Qpsk, 48000, 2400, 1, 100, 20));
        Assert.True(tracker.IsLocked);
        tracker.Process(Send(SignalKind.Qpsk, 48000, 2400, 1.5, -120, 20));
        Assert.True(tracker.IsLocked);
        Assert.Equal(-120, tracker.CarrierOffset, 8.0);
    }

    [Fact]
    public void Noise_is_not_a_signal()
    {
        var random = new Random(7);
        foreach (var kind in new[] { SignalKind.Bpsk, SignalKind.Qpsk, SignalKind.Pi4Qpsk, SignalKind.Psk8, SignalKind.Qam })
        {
            var tracker = new SymbolTracker(48000, 4800, kind);
            var iq = new float[9600];
            for (int n = 0; n < 60; n++)
            {
                for (int k = 0; k < iq.Length; k++) iq[k] = (float)(0.1 * Gauss(random));
                tracker.Process(iq);
                Assert.False(tracker.IsLocked, $"{kind} {tracker.ErrorRatio:0.0} dB");
            }
        }
    }

    [Fact]
    public void Follows_what_the_analyzer_and_the_receiver_give()
    {
        const int rate = 240_000;
        var iq = Send(SignalKind.Qpsk, rate, 4800, 2, 30_000, 25);
        var report = new SignalAnalyzer(rate).Analyze(iq, 30_000);
        Assert.Equal(SignalKind.Qpsk, report.Kind);
        var receiver = new Receiver(rate, 48000, report.Settings);
        var tracker = new SymbolTracker(48000, report.SymbolRate!.Value, report.Kind);
        for (int at = 0; at < iq.Length; at += 8192) tracker.Process(receiver.Process(iq.AsSpan(at, Math.Min(8192, iq.Length - at))));
        Assert.True(tracker.IsLocked && tracker.ErrorRatio > 18, $"{tracker.ErrorRatio:0.0} dB");
    }

    [Fact]
    public void What_has_no_constellation_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SymbolTracker(48000, 1200, SignalKind.Fsk2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SymbolTracker(48000, 20000, SignalKind.Qpsk));
    }
}
