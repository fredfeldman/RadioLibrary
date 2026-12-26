using System.Numerics;
using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

public class NoiseTests
{
    private const int Rate = 240_000, Audio = 48_000;

    private static double Db(double ratio) => 20 * Math.Log10(ratio + 1e-15);

    /// <summary>The strength of one tone in the sound.</summary>
    private static double At(ReadOnlySpan<float> x, double hz, int rate = Audio)
    {
        double re = 0, im = 0, sum = 0;
        for (int n = 0; n < x.Length; n++)
        {
            double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * n / x.Length), a = 2 * Math.PI * hz * n / rate;
            (re, im, sum) = (re + x[n] * w * Math.Cos(a), im + x[n] * w * Math.Sin(a), sum + w);
        }
        return 2 * Math.Sqrt(re * re + im * im) / sum;
    }

    /// <summary>Like a voice: harmonics of a pitch that moves, in syllables with pauses.</summary>
    private static float[] Voice(double seconds, int rate = Audio)
    {
        var v = new float[(int)(seconds * rate)];
        double phase = 0;
        for (int n = 0; n < v.Length; n++)
        {
            double t = (double)n / rate, syllable = Math.Max(0, Math.Sin(2 * Math.PI * 2.5 * t));
            phase += 2 * Math.PI * (140 + 30 * Math.Sin(2 * Math.PI * 0.9 * t)) / rate;
            double sum = 0;
            for (int k = 2; k <= 18; k++) sum += Math.Sin(k * phase + k * k) / Math.Sqrt(k);
            v[n] = (float)(0.08 * syllable * sum);
        }
        return v;
    }

    [Fact]
    public void The_blanker_takes_out_pulses_and_leaves_a_signal_alone()
    {
        var clean = Transmit(DemodMode.Usb, 1000, Rate, 2, amplitude: 0.001, noise: 1e-6);
        var pulsed = (float[])clean.Clone();
        for (int at = Rate / 4; at < Rate * 2; at += Rate / 50) for (int k = 0; k < 6; k++) pulsed[2 * (at + k)] = 0.5f;
        var plain = ReceiverSettings.For(DemodMode.Usb) with { Agc = false, Gain = 40 };
        double Purity(float[] iq, ReceiverSettings s) => Tone(Receive(new Receiver(Rate, Audio, s), iq), Audio).Purity;
        double without = Purity(pulsed, plain), with = Purity(pulsed, plain with { NoiseBlanker = 15 }), untouched = Purity(clean, plain with { NoiseBlanker = 15 });
        Assert.True(without < 0, $"without {without:0.0}");
        Assert.True(with > 25, $"with {with:0.0}");
        Assert.True(untouched > 50, $"clean {untouched:0.0}");
    }

    [Fact]
    public void The_blanker_lets_a_signal_through_that_begins_suddenly()
    {
        var iq = new float[Rate / 5 * 2];
        for (int n = Rate / 10; n < iq.Length / 2; n++) iq[2 * n] = 0.5f;
        var output = new float[iq.Length];
        new NoiseBlanker(Rate).Process(iq, output, 12);
        Assert.Equal(0.5, output[2 * (Rate / 10 + Rate / 50)], 3);
        Assert.Equal(0.5, output[^2], 3);
    }

    [Fact]
    public void Noise_reduction_lifts_a_voice_out_of_noise()
    {
        var voice = Voice(8);
        var random = new Random(2);
        var noisy = voice.Select(v => v + (float)(0.03 * Gauss(random))).ToArray();
        var reducer = new NoiseReducer(Audio);
        var output = (float[])noisy.Clone();
        for (int at = 0; at < output.Length; at += 777) reducer.Process(output.AsSpan(at, Math.Min(777, output.Length - at)), default, 1);

        // Where the voice is silent, and how much of it is left where it is not
        double pause = 0, before = 0, same = 0, own = 0;
        for (int n = 2 * Audio; n < voice.Length - reducer.Delay; n++)
        {
            float o = output[n + reducer.Delay];
            if (voice[n] == 0) (pause, before) = (pause + o * o, before + noisy[n] * noisy[n]);
            (same, own) = (same + o * voice[n], own + voice[n] * voice[n]);
        }
        Assert.True(10 * Math.Log10(before / pause) > 15, $"pauses {10 * Math.Log10(before / pause):0.0} dB");
        Assert.InRange(same / own, 0.75, 1.05);
    }

    [Fact]
    public void Noise_reduction_that_reduces_nothing_changes_nothing_but_the_time()
    {
        var voice = Voice(1);
        float[] left = (float[])voice.Clone(), right = [.. voice.Select(v => v * 0.5f)];
        var reducer = new NoiseReducer(Audio);
        reducer.Process(left, right, 0);
        for (int n = 5000; n < voice.Length - reducer.Delay; n += 7)
        {
            Assert.Equal(voice[n], left[n + reducer.Delay], 4);
            Assert.Equal(voice[n] * 0.5, right[n + reducer.Delay], 4);
        }
    }

    [Theory]
    [InlineData(DemodMode.Usb)]
    [InlineData(DemodMode.Lsb)]
    [InlineData(DemodMode.Am)]
    public void The_automatic_notch_takes_a_whistle_and_leaves_a_voice(DemodMode mode)
    {
        const double whistle = 1234.5;
        var voice = Voice(4, Rate);
        // One sideband of the voice is a matter of the transmitter; for this test, both will do.
        var iq = new float[voice.Length * 2];
        for (int n = 0; n < voice.Length; n++)
        {
            double a = 2 * Math.PI * whistle * n / Rate;
            if (mode == DemodMode.Am) iq[2 * n] = (float)(0.1 * (1 + voice[n] + 0.3 * Math.Cos(a)));
            else (iq[2 * n], iq[2 * n + 1]) = ((float)(0.02 * voice[n] + 0.02 * Math.Cos(a)), (float)((mode == DemodMode.Usb ? 0.02 : -0.02) * Math.Sin(a)));
        }
        var s = ReceiverSettings.For(mode) with { Agc = false, Gain = 30 };
        var receiver = new Receiver(Rate, Audio, s with { AutoNotch = true });
        var without = Receive(new Receiver(Rate, Audio, s), iq);
        var with = Receive(receiver, iq);
        double removed = Db(At(without.AsSpan(^Audio..), whistle) / At(with.AsSpan(^Audio..), whistle));
        Assert.True(removed > 30, $"{removed:0.0} dB");
        Assert.True(receiver.NotchedTones.Count == 1, string.Join(" ", receiver.NotchedTones));
        Assert.Equal(whistle, receiver.NotchedTones[0], 1.0);

        // The voice alone, with it and without
        var quiet = new float[iq.Length];
        for (int n = 0; n < voice.Length; n++) quiet[2 * n] = mode == DemodMode.Am ? 0.1f * (1 + voice[n]) : 0.02f * voice[n];
        receiver = new(Rate, Audio, s with { AutoNotch = true });
        Assert.Equal(Receive(new Receiver(Rate, Audio, s), quiet), Receive(receiver, quiet));
        Assert.Empty(receiver.NotchedTones);
    }

    [Theory]
    [InlineData(DemodMode.Usb)]
    [InlineData(DemodMode.Lsb)]
    [InlineData(DemodMode.Cw)]
    [InlineData(DemodMode.Dsb)]
    [InlineData(DemodMode.Nfm)]
    [InlineData(DemodMode.Wfm)]
    public void A_notch_is_where_it_is_heard(DemodMode mode)
    {
        double tone = mode == DemodMode.Cw ? 800 : 1000;
        // Morse is a carrier 100 Hz up, and heard at 700 Hz more.
        var iq = Transmit(mode, tone, Rate, 1, mode == DemodMode.Cw ? 100 : 0);
        var s = ReceiverSettings.For(mode) with { Agc = false };
        double Level(params double[] notches) => At(Receive(new Receiver(Rate, Audio, s with { Stereo = false, Notches = notches }), iq).AsSpan(^(Audio / 2)..), tone);
        double before = Level();
        Assert.True(Db(before / Level(tone)) > 40, $"{Db(before / Level(tone)):0.0} dB");
        Assert.InRange(Db(Level(tone + 200) / before), -0.5, 0.5);
    }

    [Fact]
    public void A_whistle_does_not_turn_the_voice_down()
    {
        // 20 dB stronger than the signal, which the automatic volume would follow.
        var iq = Transmit(DemodMode.Usb, 700, Rate, 3, amplitude: 0.001);
        var strong = Transmit(DemodMode.Usb, 2000, Rate, 3, amplitude: 0.01);
        for (int n = 0; n < iq.Length; n++) iq[n] += strong[n];
        double Level(double[] notches) => At(Receive(new Receiver(Rate, Audio, ReceiverSettings.For(DemodMode.Usb) with { Notches = notches }), iq).AsSpan(^Audio..), 700);
        Assert.InRange(Db(Level([2000]) / Level([])), 17, 21);
    }

    [Fact]
    public void Low_cut_and_equalizer_do_what_they_say()
    {
        double Level(double tone, Func<ReceiverSettings, ReceiverSettings> change) =>
            At(Receive(new Receiver(Rate, Audio, change(ReceiverSettings.For(DemodMode.Nfm))), Transmit(DemodMode.Nfm, tone, Rate, 1)).AsSpan(^(Audio / 2)..), tone);
        double Change(double tone, Func<ReceiverSettings, ReceiverSettings> change) => Db(Level(tone, change) / Level(tone, s => s));
        Assert.True(Change(100, s => s with { LowCut = 300 }) < -35);
        Assert.InRange(Change(300, s => s with { LowCut = 300 }), -3.5, -2.5);
        Assert.InRange(Change(1000, s => s with { LowCut = 300 }), -0.5, 0.5);
        Assert.InRange(Change(1000, s => s with { Equalizer = [new(1000, 6), new(200, -12)] }), 5.5, 6.5);
        Assert.InRange(Change(200, s => s with { Equalizer = [new(1000, 6), new(200, -12)] }), -12.5, -11);
    }

    [Fact]
    public void The_tools_give_as_much_sound_as_without_and_work_in_stereo()
    {
        var iq = Transmit(DemodMode.Wfm, 1000, Rate, 0.5);
        var all = ReceiverSettings.For(DemodMode.Wfm) with { NoiseBlanker = 15, NoiseReduction = 0.5, AutoNotch = true, Notches = [3000], LowCut = 50, Equalizer = [new(100, 3)] };
        foreach (int block in new[] { 100, 4096 })
        {
            var sound = Receive(new Receiver(Rate, Audio, all), iq, block);
            Assert.Equal(Receive(new Receiver(Rate, Audio, ReceiverSettings.For(DemodMode.Wfm)), iq, block).Length, sound.Length);
            Assert.All(sound, v => Assert.InRange(v, -1.6f, 1.6f));
        }
    }

    [Fact]
    public void Nonsense_is_refused()
    {
        var s = new ReceiverSettings();
        foreach (var bad in new[] { s with { NoiseBlanker = 0 }, s with { NoiseReduction = 1.1 }, s with { NoiseReduction = double.NaN }, s with { LowCut = -1 }, s with { NotchWidth = 0 },
            s with { Notches = [0] }, s with { Equalizer = [new(0, 3)] }, s with { Equalizer = [new(100, double.NaN)] } })
            Assert.Throws<ArgumentException>(() => new Receiver(Rate, Audio, bad));
    }
}
