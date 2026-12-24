using RadioLibrary.Demo;
using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

public class StereoTests
{
    private static ReceiverSettings Plain => ReceiverSettings.For(DemodMode.Wfm) with { DeEmphasis = 0 };

    private static (float[] Left, float[] Right) Split(float[] sound) =>
        ([.. sound.Where((_, n) => n % 2 == 0)], [.. sound.Where((_, n) => n % 2 == 1)]);

    /// <summary>How strong a tone is in the last part of the sound.</summary>
    private static double At(float[] sound, double hz)
    {
        const int size = 16384;
        var iq = new float[2 * size];
        for (int n = 0; n < size; n++) iq[2 * n] = sound[^(size - n)];
        var levels = new float[size];
        new IqSpectrum(size, FftWindow.FlatTop).Compute(iq, levels);
        return Math.Pow(10, levels[size / 2 + (int)Math.Round(hz * size / 48000)] / 20) * 2;
    }

    [Theory]
    [InlineData(192000, 1, 100e3, 34)]
    [InlineData(240000, 1, 100e3, 34)]
    [InlineData(250000, 1.0001, 100e3, 34)]
    [InlineData(1024000, 0.9999, 100e3, 34)]
    [InlineData(2400000, 1, 100e3, 34)]
    // The usual filter cuts a little off a station in stereo. A wider one shows what the decoder itself can do.
    [InlineData(1024000, 0.9999, 150e3, 42)]
    [InlineData(2400000, 1, 150e3, 42)]
    public void Left_and_right_come_apart(int rate, double clock, double filter, double apart)
    {
        var station = new SimulatedBroadcast(rate, clock) { Sound = t => (0.6 * Math.Sin(2 * Math.PI * 1000 * t), 0.4 * Math.Sin(2 * Math.PI * 5000 * t)) };
        var receiver = new Receiver(rate, 48000, Plain with { FilterLow = -filter, FilterHigh = filter });
        var (left, right) = Split(Receive(receiver, station.Next(1.2)));
        Assert.True(receiver.IsStereo);
        Assert.Equal(2, receiver.Channels);
        Assert.InRange(At(left, 1000), 0.48, 0.54);
        Assert.InRange(At(right, 5000), 0.32, 0.36);
        double one = 20 * Math.Log10(At(left, 1000) / At(right, 1000)), other = 20 * Math.Log10(At(right, 5000) / At(left, 5000));
        Assert.True(Math.Min(one, other) > apart, $"{one:0.0} and {other:0.0} dB");
        // The pilot is not for hearing.
        Assert.True(At(left, 19000) < 0.0005);
    }

    [Fact]
    public void A_mono_station_gives_the_same_on_both_sides()
    {
        var receiver = new Receiver(240000, 48000, Plain);
        var (left, right) = Split(Receive(receiver, new SimulatedBroadcast(240000) { Stereo = false }.Next(1)));
        Assert.False(receiver.IsStereo);
        Assert.Equal(left, right);
    }

    [Fact]
    public void One_channel_if_asked()
    {
        var station = new SimulatedBroadcast(240000) { Sound = t => (0.8 * Math.Sin(2 * Math.PI * 1000 * t), 0) };
        var receiver = new Receiver(240000, 48000, Plain with { Stereo = false });
        var sound = Receive(receiver, station.Next(1));
        Assert.InRange(sound.Length, 47000, 48008);
        Assert.Equal(1, receiver.Channels);
        Assert.True(receiver.IsStereo);
        Assert.InRange(Tone(sound, 48000).Amplitude, 0.33, 0.35);
        // And stereo without starting again
        receiver.Settings = receiver.Settings with { Stereo = true };
        var (left, right) = Split(Receive(receiver, station.Next(0.6)));
        Assert.True(At(left, 1000) > 50 * At(right, 1000));
    }

    [Fact]
    public void Blocks_of_any_size_give_the_same()
    {
        var iq = new SimulatedBroadcast(240000).Next(0.5);
        var whole = Receive(new Receiver(240000, 48000, Plain), iq, iq.Length);
        foreach (int block in new[] { 13, 1000 })
        {
            var parts = Receive(new Receiver(240000, 48000, Plain), iq, block);
            for (int n = 0; n < Math.Min(whole.Length, parts.Length); n++) Assert.Equal(whole[n], parts[n], 0.002f);
        }
    }
}

public class RdsTests
{
    private static Receiver Listen(int rate = 240000, double offset = 0) => new(rate, 48000, ReceiverSettings.For(DemodMode.Wfm) with { Offset = offset });

    /// <summary>The syndromes that IEC 62106 gives in annex B for each offset, by its own parity-check matrix.</summary>
    [Theory]
    [InlineData(0x0FC, 0b1111011000)]
    [InlineData(0x198, 0b1111010100)]
    [InlineData(0x168, 0b1001011100)]
    [InlineData(0x350, 0b1111001100)]
    [InlineData(0x1B4, 0b1001011000)]
    public void The_code_is_that_of_the_standard(int offset, int syndrome)
    {
        int[] matrix =
        [
            0b1000000000, 0b0100000000, 0b0010000000, 0b0001000000, 0b0000100000, 0b0000010000, 0b0000001000, 0b0000000100, 0b0000000010, 0b0000000001,
            0b1011011100, 0b0101101110, 0b0010110111, 0b1010000111, 0b1110011111, 0b1100010011, 0b1101010101, 0b1101110110, 0b0110111011, 0b1000000001,
            0b1111011100, 0b0111101110, 0b0011110111, 0b1010100111, 0b1110001111, 0b1100011011,
        ];
        foreach (int info in new[] { 0, 1, 0xD3A1, 0x8000, 0xFFFF })
        {
            int block = SimulatedBroadcast.Block(info, offset), sum = 0;
            for (int n = 0; n < 26; n++) if ((block >> 25 - n & 1) != 0) sum ^= matrix[n];
            Assert.Equal(syndrome, sum);
            Assert.Equal(offset, RdsBlocks.Remainder(block));
        }
    }

    [Theory]
    [InlineData(240000, 1, true, 0.0004)]
    [InlineData(250000, 1.0001, true, 0.0004)]
    [InlineData(1024000, 0.9999, true, 0.0004)]
    [InlineData(240000, 1.0001, false, 0.0004)]     // no pilot to hang on
    [InlineData(240000, 1, true, 0.012)]            // 15 dB over the noise
    public void A_station_tells_about_itself(int rate, double clock, bool stereo, double noise)
    {
        double offset = rate > 1e6 ? 200e3 : 0;
        var station = new SimulatedBroadcast(rate, clock) { Stereo = stereo, Noise = noise, Offset = offset };
        var receiver = Listen(rate, offset);
        // The clock comes only every 3.5 seconds, and noise may take one away.
        for (int n = 0; n < (noise > 0.01 ? 90 : 50); n++) receiver.Process(station.Next(0.1));
        var rds = receiver.Rds;
        Assert.Equal(0xD3A1, rds.ProgramId);
        Assert.Equal("RADIOLIB", rds.StationName);
        Assert.Equal("A simulated station, in stereo and with RDS", rds.RadioText);
        Assert.Equal("Pop music", rds.ProgramTypeName());
        Assert.Equal("Country", rds.ProgramTypeName(true));
        Assert.True(rds.TrafficProgram && rds.IsMusic && !rds.TrafficAnnouncement);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 14, 0, 0, TimeSpan.FromHours(2)), rds.Clock);
        Assert.Equal([89.1e6, 101.3e6], rds.AlternativeFrequencies);
    }

    [Fact]
    public void Another_station_takes_its_place()
    {
        var station = new SimulatedBroadcast(240000);
        var receiver = Listen();
        receiver.Process(station.Next(3));
        Assert.Equal("RADIOLIB", receiver.Rds.StationName);
        // Over the air, on the same frequency
        (station.ProgramId, station.StationName, station.RadioText) = (0x1234, "OTHER", "New");
        receiver.Process(station.Next(3));
        Assert.Equal((0x1234, "OTHER", "New"), (receiver.Rds.ProgramId, receiver.Rds.StationName, receiver.Rds.RadioText));
        // Tuned away
        receiver.Settings = receiver.Settings with { Offset = 60e3 };
        receiver.Process(new float[1000]);
        Assert.Equal(RdsData.None, receiver.Rds);
    }

    [Fact]
    public void Noise_says_nothing()
    {
        var receiver = Listen();
        var noise = new SimulatedBroadcast(240000) { Amplitude = 0, Noise = 0.05 };
        for (int n = 0; n < 12; n++)
        {
            receiver.Process(noise.Next(1));
            Assert.False(receiver.IsStereo);
            Assert.Equal(RdsData.None, receiver.Rds);
        }
    }

    [Fact]
    public void Text_without_an_end_and_letters_beyond_ascii()
    {
        var groups = new RdsGroups();
        void Part(int part, string four) => groups.Read(0x1111, 2 << 12 | part, four[0] << 8 | four[1], four[2] << 8 | four[3]);
        for (int turn = 0; turn < 3; turn++)
        {
            Part(0, "Caf\u0082");
            Part(1, " now");
            if (turn == 0) Assert.Equal("", groups.Data.RadioText);
        }
        Assert.Equal("Café now", groups.Data.RadioText);
    }
}
