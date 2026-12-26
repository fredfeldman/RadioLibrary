using System.Diagnostics;
using System.Numerics;
using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

public class ReceiverTests
{
    [Theory]
    [InlineData(DemodMode.Usb, DemodMode.Lsb)]
    [InlineData(DemodMode.Lsb, DemodMode.Usb)]
    [InlineData(DemodMode.Digu, DemodMode.Digl)]
    [InlineData(DemodMode.Digl, DemodMode.Digu)]
    public void The_other_sideband_is_gone(DemodMode mode, DemodMode other)
    {
        var receiver = new Receiver(96000, 48000, ReceiverSettings.For(mode) with { Agc = false });
        double right = Tone(Receive(receiver, Transmit(mode, 1000, 96000, 0.8)), 48000).Amplitude;
        receiver = new Receiver(96000, 48000, ReceiverSettings.For(mode) with { Agc = false });
        double wrong = Tone(Receive(receiver, Transmit(other, 1000, 96000, 0.8)), 48000).Amplitude;
        Assert.True(20 * Math.Log10(right / wrong) > 60);
    }

    [Theory]
    [InlineData(DemodMode.Digu)]
    [InlineData(DemodMode.Digl)]
    public void Data_modes_are_flat_and_leave_the_level_alone(DemodMode mode)
    {
        foreach (double tone in new[] { 200.0, 1000, 2500, 3800 })
            foreach (double amplitude in new[] { 0.001, 0.5 })
            {
                var sound = Receive(new Receiver(96000, 48000, ReceiverSettings.For(mode)), Transmit(mode, tone, 96000, 0.6, 0, amplitude));
                Assert.InRange(20 * Math.Log10(Tone(sound, 48000).Amplitude / amplitude), -0.3, 0.3);
            }
        var louder = Receive(new Receiver(96000, 48000, ReceiverSettings.For(mode) with { Gain = 20 }), Transmit(mode, 1000, 96000, 0.6, 0, 0.01));
        Assert.InRange(Tone(louder, 48000).Amplitude, 0.097, 0.103);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(35)]
    [InlineData(-120)]
    [InlineData(400)]
    public void Sam_finds_a_carrier_beside_the_tuned_frequency(double off)
    {
        var receiver = new Receiver(96000, 48000, ReceiverSettings.For(DemodMode.Sam) with { Offset = 10000 });
        var (hz, amplitude, purity) = Tone(Receive(receiver, Transmit(DemodMode.Sam, 1000, 96000, 2, 10000 + off, 0.1, 0.0001)), 48000);
        Assert.Equal(off, receiver.CarrierOffset, 1.0);
        Assert.Equal(1000, hz, 3.0);
        Assert.InRange(amplitude, 0.47, 0.53);
        Assert.True(purity > 40, $"{purity:0.0} dB");
    }

    [Fact]
    public void Sam_stays_clean_when_the_carrier_fades()
    {
        // The carrier goes from 1 down to 0.25 while the sidebands stay at 0.5, as on short wave; and it is 20 Hz off.
        const int rate = 48000;
        var iq = new float[2 * rate * 2];
        for (int n = 0; n < iq.Length / 2; n++)
        {
            double t = (double)n / rate, carrier = Math.Max(0.25, 1 - t);
            var z = Complex.FromPolarCoordinates(0.1 * (carrier + 0.5 * Math.Sin(2 * Math.PI * 1000 * t)), 2 * Math.PI * 20 * t);
            (iq[2 * n], iq[2 * n + 1]) = ((float)z.Real, (float)z.Imaginary);
        }
        double Purity(DemodMode mode) => Tone(Receive(new Receiver(rate, 48000, ReceiverSettings.For(mode)), iq), 48000).Purity;
        double sam = Purity(DemodMode.Sam), am = Purity(DemodMode.Am);
        Assert.True(sam > 40, $"SAM {sam:0.0} dB");
        Assert.True(am < 15, $"AM {am:0.0} dB");
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(250000)]
    [InlineData(2400000)]
    public void Raw_is_the_tuned_signal_as_I_and_Q(int rate)
    {
        const int size = 8192;
        // 0.1 at 3 kHz above the tuned frequency, 0.05 at 7 kHz below it, and one outside the filter.
        double offset = rate == 48000 ? 0 : 50e3;
        var iq = Transmit(DemodMode.Usb, 3000, rate, 0.5, offset);
        var low = Transmit(DemodMode.Lsb, 7000, rate, 0.5, offset, 0.05);
        var outside = rate == 48000 ? new float[iq.Length] : Transmit(DemodMode.Usb, 26000, rate, 0.5, offset, 0.5);
        for (int i = 0; i < iq.Length; i++) iq[i] += low[i] + outside[i];
        var receiver = new Receiver(rate, 48000, ReceiverSettings.For(DemodMode.Raw) with { Offset = offset });
        var raw = Receive(receiver, iq);
        Assert.Equal(2, receiver.Channels);
        Assert.InRange(raw.Length, 2 * 48000 * 0.45, 2 * 48000 * 0.5 + 4);

        var levels = new float[size];
        new IqSpectrum(size, FftWindow.FlatTop).Compute(raw.AsSpan(raw.Length - 2 * size), levels);
        float At(double hz) => levels[size / 2 + (int)Math.Round(hz * size / 48000)];
        Assert.Equal(-20, At(3000), 0.3f);
        Assert.Equal(-26, At(-7000), 0.3f);
        // No mirror images, nothing folded in.
        for (int b = 0; b < size; b++)
        {
            double hz = (b - size / 2) * 48000.0 / size;
            if (Math.Abs(hz - 3000) > 60 && Math.Abs(hz + 7000) > 60) Assert.True(levels[b] < -80, $"{hz:0} Hz: {levels[b]:0.0} dB");
        }

        receiver.Settings = ReceiverSettings.For(DemodMode.Usb);
        receiver.Process(iq);
        Assert.Equal(1, receiver.Channels);
    }

    [Fact]
    public void A_strong_neighbour_does_not_disturb()
    {
        // 40 dB stronger, 25 kHz away; and another where the decimation would fold it onto the channel.
        var wanted = Transmit(DemodMode.Nfm, 1000, 2400000, 0.8, 100e3, 0.005);
        foreach (double away in new[] { 125e3, 100e3 + 2400000 / 8.0, -500e3 })
        {
            var both = wanted.Zip(Transmit(DemodMode.Nfm, 440, 2400000, 0.8, away, 0.5), (a, b) => a + b).ToArray();
            var (hz, _, purity) = Tone(Receive(new Receiver(2400000, 48000, ReceiverSettings.For(DemodMode.Nfm) with { Offset = 100e3 }), both), 48000);
            Assert.Equal(1000, hz, 3.0);
            Assert.True(purity > 25, $"{away}: {purity:0.0} dB");
        }
    }

    [Fact]
    public void Blocks_of_any_size_give_the_same_sound()
    {
        var iq = Transmit(DemodMode.Nfm, 1000, 250000, 0.2, 20000);
        var settings = ReceiverSettings.For(DemodMode.Nfm) with { Offset = 20000 };
        var whole = Receive(new Receiver(250000, 44100, settings), iq, iq.Length);
        foreach (int block in new[] { 1, 7, 1000 })
        {
            var parts = Receive(new Receiver(250000, 44100, settings), iq, block);
            Assert.InRange(parts.Length, whole.Length - 1, whole.Length + 1);
            for (int i = 0; i < Math.Min(parts.Length, whole.Length); i++) Assert.Equal(whole[i], parts[i], 0.001f);
        }
    }

    [Fact]
    public void Squelch_closes_on_noise_and_opens_on_a_signal()
    {
        var receiver = new Receiver(48000, 48000, ReceiverSettings.For(DemodMode.Nfm) with { Squelch = -40 });
        Assert.All(Receive(receiver, Transmit(DemodMode.Nfm, 1000, 48000, 0.5, 0, 0, 0.002)), v => Assert.Equal(0, v));
        Assert.False(receiver.SquelchOpen);
        var sound = Receive(receiver, Transmit(DemodMode.Nfm, 1000, 48000, 0.8, 0, 0.1, 0.002));
        Assert.True(receiver.SquelchOpen);
        Assert.Equal(1000, Tone(sound, 48000).Hz, 3.0);
        // Silence still has samples, so that a player does not run dry.
        Assert.InRange(Receive(receiver, new float[96000]).Length, 47000, 48001);
        Assert.False(receiver.SquelchOpen);
    }

    [Fact]
    public void Automatic_volume_makes_weak_and_strong_alike()
    {
        foreach (double amplitude in new[] { 0.0001, 0.9 })
        {
            var sound = Receive(new Receiver(48000, 48000, ReceiverSettings.For(DemodMode.Usb)), Transmit(DemodMode.Usb, 1000, 48000, 0.8, 0, amplitude));
            Assert.InRange(Tone(sound, 48000).Amplitude, 0.32, 0.38);
        }
    }

    [Fact]
    public void De_emphasis_takes_the_highs_down()
    {
        double Level(double tone, double microseconds) => Tone(Receive(new Receiver(240000, 48000, ReceiverSettings.For(DemodMode.Wfm) with { DeEmphasis = microseconds, Stereo = false }),
            Transmit(DemodMode.Wfm, tone, 240000, 0.8)), 48000).Amplitude;
        // 75 µs: 1 / sqrt(1 + (2 pi f tau)^2)
        foreach (double tone in new[] { 1000.0, 5000, 10000 })
            Assert.Equal(-10 * Math.Log10(1 + Math.Pow(2 * Math.PI * tone * 75e-6, 2)), 20 * Math.Log10(Level(tone, 75) / Level(tone, 0)), 0.5);
    }

    [Fact]
    public void Settings_change_while_it_runs()
    {
        var receiver = new Receiver(96000);
        var iq = Transmit(DemodMode.Usb, 1000, 96000, 0.8, 10000);
        foreach (var mode in Enum.GetValues<DemodMode>())
        {
            if (mode == DemodMode.Wfm) continue;
            receiver.Settings = ReceiverSettings.For(mode) with { Offset = 5000 };
            Assert.All(Receive(receiver, iq), v => Assert.True(float.IsFinite(v)));
        }
        receiver.Settings = ReceiverSettings.For(DemodMode.Usb) with { Offset = 10000 };
        Assert.Equal(1000, Tone(Receive(receiver, iq), 48000).Hz, 3.0);
        Assert.Throws<ArgumentException>(() => receiver.Settings = receiver.Settings with { FilterLow = 5000 });
        Assert.Throws<ArgumentException>(() => receiver.Process(new float[3]));
    }

    [Fact]
    public void A_carrier_is_0_dB_at_its_bin()
    {
        var levels = new float[1024];
        foreach (var window in Enum.GetValues<FftWindow>())
        {
            new IqSpectrum(1024, window).Compute(Transmit(DemodMode.Cw, 1, 1024, 1, 100, 1), levels);
            Assert.Equal(612, Array.IndexOf(levels, levels.Max()));
            Assert.Equal(0, levels[612], 0.01f);
        }
    }

    [Fact]
    public void Fast_enough_for_a_wide_radio()
    {
        var iq = Transmit(DemodMode.Wfm, 1000, 2400000, 0.5, 300e3);
        var receiver = new Receiver(2400000, 48000, ReceiverSettings.For(DemodMode.Wfm) with { Offset = 300e3 });
        receiver.Process(iq);
        // Not a measurement, only a guard: even unoptimised and beside other tests it must keep up. The best of some
        // tries, as another program may take the processor during one.
        double best = double.PositiveInfinity;
        for (int n = 0; n < 8 && best >= 0.5; n++)
        {
            var watch = Stopwatch.StartNew();
            receiver.Process(iq);
            best = Math.Min(best, watch.Elapsed.TotalSeconds);
        }
        Assert.True(best < 0.5, $"{best * 1000:0} ms for 500 ms");
    }
}
