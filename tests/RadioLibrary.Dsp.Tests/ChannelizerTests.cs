using System.Numerics;
using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

public class ChannelizerTests
{
    /// <summary>Carriers without a beginning or end.</summary>
    private static float[] Carriers(int rate, double seconds, params (double Hz, double Amplitude)[] carriers)
    {
        var iq = new float[(int)(rate * seconds) * 2];
        for (int n = 0; n < iq.Length / 2; n++)
        {
            Complex z = 0;
            foreach (var (hz, amplitude) in carriers) z += Complex.FromPolarCoordinates(amplitude, 2 * Math.PI * hz * n / rate);
            (iq[2 * n], iq[2 * n + 1]) = ((float)z.Real, (float)z.Imaginary);
        }
        return iq;
    }

    private static float[] Run(Channelizer channelizer, Channelizer.Channel channel, float[] iq, int block = 4096)
    {
        var made = new List<float>();
        for (int i = 0; i < iq.Length; i += 2 * block)
        {
            channelizer.Process(iq.AsSpan(i, Math.Min(2 * block, iq.Length - i)));
            made.AddRange(channel.Samples);
        }
        return [.. made];
    }

    /// <summary>In dB, how strong a frequency is in the last part, by a sharp window.</summary>
    private static double Level(float[] iq, double hz, double rate)
    {
        int size = Math.Min(iq.Length / 2, 4096);
        var window = Fft.Window(FftWindow.BlackmanHarris, size);
        Complex sum = 0;
        for (int n = 0; n < size; n++)
        {
            int at = iq.Length - 2 * (size - n);
            sum += new Complex(iq[at], iq[at + 1]) * Complex.FromPolarCoordinates(window[n], -2 * Math.PI * hz * n / rate);
        }
        return 20 * Math.Log10(sum.Magnitude / window.Sum() + 1e-12);
    }

    [Theory]
    [InlineData(2_400_000, 16_000, 40_000)]
    [InlineData(2_048_000, 12_500, 32_000)]
    [InlineData(250_000, 12_500, 31_250)]
    [InlineData(192_000, 3_000, 8_000)]
    [InlineData(10_000_000, 200_000, 500_000)]
    [InlineData(48_000, 9_600, 24_000)]
    public void Has_a_whole_rate_with_room_for_the_signal(int rate, double bandwidth, int expected) =>
        Assert.Equal(expected, new Channelizer(rate, bandwidth).ChannelRate);

    [Theory]
    [InlineData(2_400_000, 16_000)]
    [InlineData(250_000, 12_500)]
    [InlineData(191_999, 6_000)]
    [InlineData(48_000, 9_600)]
    public void The_signal_is_as_it_was_and_the_others_are_gone(int rate, double bandwidth)
    {
        var random = new Random(3);
        for (int round = 0; round < 6; round++)
        {
            var channelizer = new Channelizer(rate, bandwidth);
            double offset = (random.NextDouble() - 0.5) * 0.7 * rate, inside = (random.NextDouble() - 0.5) * bandwidth * 0.98;
            // One that would fold onto the same place, and one anywhere else
            double real = rate / Math.Round((double)rate / channelizer.ChannelRate);
            double folds = offset + inside + (offset > 0 ? -real : real);
            var made = Run(channelizer, channelizer.Add(offset), Carriers(rate, 4200 / real + 0.02, (offset + inside, 0.001)));
            Assert.InRange(Level(made, inside, real), -60.02, -59.98);

            channelizer = new(rate, bandwidth);
            made = Run(channelizer, channelizer.Add(offset), Carriers(rate, 4200 / real + 0.02, (folds, 1)));
            Assert.True(Level(made, inside, real) < -75, $"{Level(made, inside, real):0} dB");
        }
    }

    [Fact]
    public void Many_channels_are_the_same_as_few_and_blocks_may_have_any_size()
    {
        var iq = Transmit(DemodMode.Nfm, 1000, 240_000, 0.1, 33_300, 0.5, 0.1);
        float[] Make(int others, int block)
        {
            var channelizer = new Channelizer(240_000, 12_500);
            var channel = channelizer.Add(33_300);
            for (int n = 0; n < others; n++) channelizer.Add(n * 1000 - 50_000);
            return Run(channelizer, channel, iq, block);
        }
        var expected = Make(0, 4096);
        Assert.InRange(expected.Length / 2, 4000, 4001);
        foreach (var made in new[] { Make(100, 4096), Make(0, 1), Make(100, 77), Make(3, 24_000) })
        {
            Assert.Equal(expected.Length, made.Length);
            for (int i = 0; i < made.Length; i++) Assert.Equal(expected[i], made[i], 1e-5f);
        }
    }

    [Fact]
    public void Moves_without_a_jump()
    {
        // Across many channels of the grid, in small steps, while a carrier goes through
        var channelizer = new Channelizer(240_000, 12_500);
        var channel = channelizer.Add(0);
        var iq = Carriers(240_000, 0.5, (10_000, 1));
        var made = new List<Complex>();
        for (int i = 0; i < iq.Length; i += 480)
        {
            channel.Offset = 6000 + 8000.0 * i / iq.Length;
            channelizer.Process(iq.AsSpan(i, 480));
            for (int n = 0; n < channel.Samples.Length; n += 2) made.Add(new(channel.Samples[n], channel.Samples[n + 1]));
        }
        // At most 4 kHz of 30: some 48 degrees from one sample to the next
        for (int n = 200; n < made.Count; n++)
        {
            Assert.Equal(1, made[n].Magnitude, 0.01);
            Assert.InRange(Math.Abs((made[n] / made[n - 1]).Phase), 0, 0.9);
        }
    }

    [Fact]
    public void Receivers_hear_each_their_own_station()
    {
        const int rate = 1_200_000;
        var stations = Enumerable.Range(0, 60).Select(n => (Offset: -500e3 + n * 17_000.0, Tone: 400.0 + 25 * n)).ToArray();
        var iq = new float[rate];
        foreach (var (offset, tone) in stations)
        {
            var one = Transmit(DemodMode.Nfm, tone, rate, 0.5, offset, 0.01);
            for (int i = 0; i < iq.Length; i++) iq[i] += one[i];
        }
        var channelizer = new Channelizer(rate, 16_000);
        var receivers = stations.Select(s => (Channel: channelizer.Add(s.Offset), Receiver: new Receiver(channelizer.ChannelRate, 48000), Sound: new List<float>())).ToArray();
        for (int i = 0; i < iq.Length; i += 80_000)
        {
            channelizer.Process(iq.AsSpan(i, 80_000));
            Parallel.ForEach(receivers, r => r.Sound.AddRange(r.Receiver.Process(r.Channel.Samples)));
        }
        for (int n = 0; n < stations.Length; n++)
        {
            var (hz, amplitude, purity) = Tone([.. receivers[n].Sound], 48000);
            Assert.Equal(stations[n].Tone, hz, 3.0);
            Assert.InRange(amplitude, 0.4, 0.55);
            Assert.True(purity > 40, $"{n}: {purity:0} dB");
        }
    }

    [Fact]
    public void Channels_come_and_go()
    {
        var channelizer = new Channelizer(48_000, 9_000);
        var iq = Carriers(48_000, 0.1, (5000, 1));
        channelizer.Process(iq);
        var channel = channelizer.Add(5000);
        Assert.True(channel.Samples.IsEmpty);
        channelizer.Process(iq);
        Assert.Equal(1, Math.Abs(channel.Samples[^2]) + Math.Abs(channel.Samples[^1]), 0.45);
        // Beyond what is received there is nobody.
        channel.Offset = 24_001;
        channelizer.Process(iq);
        Assert.Equal(0, channel.Samples[^1]);
        Assert.True(channelizer.Remove(channel));
        Assert.False(channelizer.Remove(channel));
        Assert.Empty(channelizer.Channels);
        channelizer.Process([]);
    }

    [Fact]
    public void Refuses_what_makes_no_sense()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Channelizer(1000, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Channelizer(48_000, 10_000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Channelizer(48_000, 0));
        var channelizer = new Channelizer(48_000, 5_000);
        Assert.Throws<ArgumentException>(() => channelizer.Add(double.NaN));
        Assert.Throws<ArgumentException>(() => channelizer.Process(new float[3]));
    }
}
