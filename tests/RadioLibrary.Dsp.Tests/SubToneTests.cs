using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

public class SubToneTests
{
    private const int Rate = 48_000;

    /// <summary>A handheld: voice around 1 kHz, and what is below it.</summary>
    /// <param name="below">In Hz of swing, by the time.</param>
    private static float[] Handheld(Func<double, double> below, double seconds, double noise = 0.001, double mistuned = 0, double voice = 2000)
    {
        var random = new Random(3);
        var iq = new float[(int)(Rate * seconds) * 2];
        double phase = 0, pitch = 0;
        for (int n = 0; n < iq.Length / 2; n++)
        {
            double t = (double)n / Rate;
            pitch += 2 * Math.PI * (900 + 300 * Math.Sin(5 * t)) / Rate;
            phase += 2 * Math.PI * (mistuned + below(t) + voice * Math.Sin(pitch)) / Rate;
            (iq[2 * n], iq[2 * n + 1]) = ((float)(0.1 * Math.Cos(phase) + noise * Gauss(random)), (float)(0.1 * Math.Sin(phase) + noise * Gauss(random)));
        }
        return iq;
    }

    private static Func<double, double> Code(int code, double sign = 1)
    {
        int word = SubTone.Word(code);
        return t => sign * ((word >> (int)(t * 134.4) % 23 & 1) != 0 ? 600 : -600);
    }

    private static SubTone? Heard(float[] iq)
    {
        var receiver = new Receiver(Rate, Rate, ReceiverSettings.For(DemodMode.Nfm));
        Receive(receiver, iq);
        return receiver.SubTone;
    }

    [Fact]
    public void Codes_have_the_words_of_the_standard()
    {
        Assert.Equal(0x763813, SubTone.Word(23));
        // No two look alike, wherever they begin.
        Assert.Equal(SubTone.Codes.Count, SubTone.Codes.Select(c => SubTone.Turned(SubTone.Word(c))).Distinct().Count());
        // From the usual tables of inverted codes
        foreach (var (code, inverted) in new[] { (23, 47), (25, 244), (32, 51), (74, 174), (114, 712), (125, 365), (205, 263), (411, 226), (606, 631), (754, 116) })
        {
            Assert.Equal(SubTone.Dcs(inverted), SubTone.Dcs(code, true));
            Assert.Equal(SubTone.Dcs(code), SubTone.Dcs(inverted, true));
        }
        Assert.Equal("D023", SubTone.Dcs(23).ToString());
        Assert.Equal("100.0 Hz", SubTone.Ctcss(100.2).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => SubTone.Dcs(24));
        Assert.Throws<ArgumentOutOfRangeException>(() => SubTone.Ctcss(1000));
    }

    [Fact]
    public void Every_tone_is_told_from_its_neighbours() => Parallel.ForEach(SubTone.Tones, tone =>
    {
        // As far off as a cheap crystal
        Assert.Equal(SubTone.Ctcss(tone), Heard(Handheld(t => 600 * Math.Sin(2 * Math.PI * (tone + 0.3) * t), 1.2, 0.01, 700)));
    });

    [Fact]
    public void Every_code_is_told() => Parallel.ForEach(SubTone.Codes, code =>
    {
        Assert.Equal(SubTone.Dcs(code), Heard(Handheld(Code(code), 1.2, 0.01, 700)));
    });

    [Fact]
    public void An_inverted_code_is_another_one() => Assert.Equal(SubTone.Dcs(47), Heard(Handheld(Code(23, -1), 1.2)));

    [Fact]
    public void Nothing_is_found_where_nothing_is_sent()
    {
        var receiver = new Receiver(Rate, Rate, ReceiverSettings.For(DemodMode.Nfm));
        var random = new Random(4);
        var iq = new float[2 * Rate / 20];
        for (int n = 0; n < 60 * 20; n++)
        {
            for (int k = 0; k < iq.Length; k++) iq[k] = (float)(0.01 * Gauss(random));
            receiver.Process(iq);
            Assert.Null(receiver.SubTone);
        }
        Assert.Null(Heard(Handheld(_ => 0, 3)));
    }

    [Fact]
    public void The_squelch_opens_for_its_tone_only()
    {
        var silence = new float[2 * Rate];
        var random = new Random(5);
        for (int k = 0; k < silence.Length; k++) silence[k] = (float)(0.01 * Gauss(random));
        foreach (var (sent, wanted, opens) in new[] { (100.0, SubTone.Ctcss(100), true), (103.5, SubTone.Ctcss(100), false), (100.0, SubTone.Dcs(23), false) })
        {
            var receiver = new Receiver(Rate, Rate, ReceiverSettings.For(DemodMode.Nfm) with { ToneSquelch = wanted });
            Assert.All(Receive(receiver, silence)[2000..], v => Assert.Equal(0, v, 3));
            Assert.False(receiver.SquelchOpen);
            var sound = Receive(receiver, Handheld(t => 600 * Math.Sin(2 * Math.PI * sent * t), 2));
            Assert.Equal(opens, receiver.SquelchOpen);
            Assert.Equal(opens, sound[^9600..].Max() > 0.3f);
            Assert.Equal(SubTone.Ctcss(sent), receiver.SubTone);
            Receive(receiver, silence);
            Assert.False(receiver.SquelchOpen);
            Assert.Null(receiver.SubTone);
        }
    }

    [Fact]
    public void The_tone_itself_is_not_heard()
    {
        var iq = Handheld(t => 600 * Math.Sin(2 * Math.PI * 100 * t), 2, voice: 0);
        double Loud(ReceiverSettings s) => Receive(new Receiver(Rate, Rate, s), iq)[^9600..].Max();
        var plain = ReceiverSettings.For(DemodMode.Nfm);
        Assert.True(Loud(plain) > 0.1);
        Assert.True(Loud(plain with { ToneSquelch = SubTone.Ctcss(100) }) < 0.01);
    }
}
