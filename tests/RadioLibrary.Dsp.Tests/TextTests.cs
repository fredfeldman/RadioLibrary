using RadioLibrary.Demo;
using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

public class TextTests
{
    private const string Fox = "THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG 0123456789";

    /// <summary>Silence, the sound and silence again, all with noise. The ratio is in 2.5 kHz, as is usual.</summary>
    private static float[] OnAir(float[] sound, int rate, double ratio = 60, double pause = 1.5, int seed = 1)
    {
        var random = new Random(seed);
        double power = sound.Where(v => v != 0).Average(v => (double)v * v), noise = Math.Sqrt(power * Math.Pow(10, -ratio / 10) * rate / 2 / 2500);
        int before = (int)(pause * rate);
        return [.. Enumerable.Range(0, sound.Length + 2 * before).Select(n => (float)((n >= before && n < before + sound.Length ? sound[n - before] : 0) + noise * Gauss(random)))];
    }

    private static string Read(TextDecoder decoder, float[] sound, int block = 1601)
    {
        var text = new System.Text.StringBuilder();
        for (int at = 0; at < sound.Length; at += block) text.Append(decoder.Process(sound.AsSpan(at, Math.Min(block, sound.Length - at))));
        return text.ToString();
    }

    private static float[] Noise(int rate, double seconds)
    {
        var random = new Random(9);
        return [.. Enumerable.Range(0, (int)(rate * seconds)).Select(_ => (float)(0.1 * Gauss(random)))];
    }

    // ── Morse ──

    [Theory]
    [InlineData(48000, 20, 700)]
    [InlineData(48000, 12, 450)]
    [InlineData(44100, 35, 900)]
    [InlineData(12000, 8, 600)]
    [InlineData(8000, 50, 800)]
    public void Reads_morse_of_any_speed_and_pitch(int rate, double speed, double pitch)
    {
        var decoder = new CwDecoder(rate);
        Assert.Equal(Fox + " ", Read(decoder, OnAir(SimulatedModems.Morse(Fox, rate, speed, pitch), rate, 40, 3)));
        Assert.Equal(speed, decoder.Speed, speed * 0.05);
        Assert.Equal(pitch, decoder.Pitch, 5.0);
    }

    [Theory]
    [InlineData(-2, 0)]
    [InlineData(-4, 3)]
    public void Reads_weak_morse(double ratio, int wrong)
    {
        string text = Read(new CwDecoder(12000), OnAir(SimulatedModems.Morse(Fox, 12000), 12000, ratio, 3));
        Assert.True(Distance(Fox, text.Trim()) <= wrong, text);
    }

    [Fact]
    public void Reads_the_first_letters_and_short_calls_of_two_stations()
    {
        // One is quicker, and at another pitch.
        float[] sound = [.. SimulatedModems.Morse("E TEST", 12000, 15), .. new float[60000], .. SimulatedModems.Morse("TU 5NN = K", 12000, 30, 600)];
        Assert.Equal("E TEST TU 5NN = K ", Read(new CwDecoder(12000), OnAir(sound, 12000, 30, 3)));
    }

    [Fact]
    public void Morse_with_shaky_hands_is_still_read()
    {
        var random = new Random(3);
        var sound = new List<float>();
        void Add(bool on, double dots)
        {
            int length = (int)(720 * dots * (1 + 0.15 * (2 * random.NextDouble() - 1)));
            for (int n = 0; n < length; n++) sound.Add(on ? (float)(0.3 * Math.Sin(2 * Math.PI * 700 * sound.Count / 12000)) : 0);
        }
        foreach (char c in Fox)
        {
            if (c == ' ') { Add(false, 4); continue; }
            foreach (char s in CwDecoder.Morse(c)!) { Add(true, s == '.' ? 1 : 3); Add(false, 1); }
            Add(false, 2);
        }
        Assert.Equal(Fox, Read(new CwDecoder(12000), OnAir([.. sound], 12000, 20, 3)).Trim());
    }

    [Fact]
    public void Morse_from_the_receiver()
    {
        // Keyed as the receiver gets it: a carrier 100 Hz up.
        const int rate = 240_000;
        var key = SimulatedModems.Morse("CQ CQ DE PA0ABC", 48000, 25, 700, 1);
        var random = new Random(4);
        var iq = new float[2 * 5 * key.Length];
        for (int n = 0; n < iq.Length / 2; n++)
        {
            // The hull of the tone is what the key does.
            double hull = 0;
            for (int k = -40; k <= 40; k++) if (n / 5 + k is var at && at >= 0 && at < key.Length) hull = Math.Max(hull, Math.Abs(key[at]));
            double a = 2 * Math.PI * 100 * n / rate;
            (iq[2 * n], iq[2 * n + 1]) = ((float)(0.01 * hull * Math.Cos(a) + 0.001 * Gauss(random)), (float)(0.01 * hull * Math.Sin(a) + 0.001 * Gauss(random)));
        }
        iq = [.. iq, .. new float[2 * 3 * rate]];
        Assert.Equal("CQ CQ DE PA0ABC", Read(new CwDecoder(48000), Receive(new Receiver(rate, 48000, ReceiverSettings.For(DemodMode.Cw)), iq)).Trim());
    }

    // ── RTTY ──

    [Theory]
    [InlineData(48000, 45.45, 170, false)]
    [InlineData(44100, 50, 450, true)]
    [InlineData(8000, 75, 170, false)]
    public void Reads_teletype(int rate, double baud, double shift, bool reversed)
    {
        const string text = "RYRYRY CQ DE PA0ABC\nNAME IS (JAN) 599-001 AT 14:30, OK?";
        var decoder = new RttyDecoder(rate, 1500, shift, baud) { IsReversed = reversed };
        var sound = SimulatedModems.Rtty(text, rate, 1500, reversed ? -shift : shift, baud);
        Assert.Equal(text, Read(decoder, OnAir(sound, rate, 20)));
    }

    [Fact]
    public void Reads_weak_teletype()
    {
        string text = Read(new RttyDecoder(12000), OnAir(SimulatedModems.Rtty(Fox, 12000), 12000, -3));
        Assert.True(Distance(Fox, text) <= 2, text);
    }

    [Fact]
    public void Teletype_a_little_off_tune()
    {
        Assert.Equal(Fox, Read(new RttyDecoder(12000), OnAir(SimulatedModems.Rtty(Fox, 12000, 2210 + 15, 170, 45.6), 12000, 15)));
    }

    // ── PSK31 ──

    [Fact]
    public void The_codes_of_psk31_are_the_shortest_there_are()
    {
        var codes = Enumerable.Range(0, 128).Select(n => Psk31Decoder.Varicode((char)n)!).ToArray();
        Assert.Equal(128, codes.Distinct().Count());
        Assert.All(codes, c => Assert.True(c.Length <= 10 && c[0] == '1' && c[^1] == '1' && !c.Contains("00")));
        // All 88 with up to nine bits are in use, and there are no more of them.
        Assert.Equal(88, codes.Count(c => c.Length < 10));
        Assert.Equal("11", Psk31Decoder.Varicode('e'));
        Assert.Equal("111111", Psk31Decoder.Varicode('p'));
        Assert.Null(Psk31Decoder.Varicode('é'));
    }

    [Theory]
    [InlineData(48000, 1000, 0)]
    [InlineData(44100, 1500, 5)]
    [InlineData(8000, 700, -5)]
    public void Reads_psk31(int rate, double frequency, double off)
    {
        string text = new([.. Enumerable.Range(32, 95).Select(n => (char)n)]);
        var decoder = new Psk31Decoder(rate, frequency);
        Assert.Equal(text, Read(decoder, OnAir(SimulatedModems.Psk31(text, rate, frequency + off), rate, 15)));
        Assert.Equal(frequency + off, decoder.Frequency, 1.0);
    }

    [Fact]
    public void Reads_weak_psk31()
    {
        string text = Read(new Psk31Decoder(8000), OnAir(SimulatedModems.Psk31(Fox, 8000), 8000, -7));
        Assert.True(Distance(Fox, text) <= 2, text);
    }

    // ── All ──

    [Fact]
    public void Noise_and_steady_tones_say_next_to_nothing()
    {
        const int rate = 12000;
        var noise = Noise(rate, 120);
        var tone = Enumerable.Range(0, 20 * rate).Select(n => (float)(0.3 * Math.Sin(2 * Math.PI * 1000 * n / rate))).ToArray();
        foreach (var make in new Func<TextDecoder>[] { () => new CwDecoder(rate), () => new RttyDecoder(rate), () => new Psk31Decoder(rate) })
        {
            string text = Read(make(), noise);
            Assert.True(text.Length <= 6, $"{make().GetType().Name}: {text}");
            text = Read(make(), tone);
            Assert.True(text.Trim().Length <= 1, $"{make().GetType().Name} with a tone: {text}");
            text = Read(make(), [.. new float[rate], float.NaN, float.PositiveInfinity, .. new float[rate]]);
            Assert.Equal("", text);
        }
    }

    [Fact]
    public void Reset_forgets_the_last_station()
    {
        foreach (var (decoder, sound) in new (TextDecoder, float[])[] {
            (new CwDecoder(12000), SimulatedModems.Morse(Fox, 12000)), (new RttyDecoder(12000), SimulatedModems.Rtty(Fox, 12000)), (new Psk31Decoder(12000), SimulatedModems.Psk31(Fox, 12000)) })
        {
            Read(decoder, sound[..(sound.Length / 2)]);
            decoder.Reset();
            Assert.False(decoder.HasSignal);
            Assert.Equal(Fox, Read(decoder, OnAir(sound, 12000, 30, 3)).Trim());
        }
    }

    /// <summary>How many letters are wrong, missing or too many.</summary>
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int k = 1; k <= b.Length; k++) (corner, row[k]) = (row[k], Math.Min(Math.Min(row[k], row[k - 1]) + 1, corner + (a[i - 1] == b[k - 1] ? 0 : 1)));
        }
        return row[^1];
    }
}
