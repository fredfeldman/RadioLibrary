using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

/// <summary>What must not be heard: clicks, holes, a constant offset, and stations that are not there.</summary>
public class SmoothTests
{
    private const int Rate = 240_000;

    /// <summary>What is left when a steady tone is taken out: each sample follows from the two before.</summary>
    private static double Click(float[] sound, double tone)
    {
        double turn = 2 * Math.Cos(2 * Math.PI * tone / 48000), worst = 0;
        for (int n = 2; n < sound.Length; n++) worst = Math.Max(worst, Math.Abs(sound[n] - turn * sound[n - 1] + sound[n - 2]));
        return worst;
    }

    /// <summary>The softest and the loudest peak in pieces of 10 ms.</summary>
    private static (double Least, double Most) Peaks(float[] sound)
    {
        var peaks = sound.Chunk(480).Where(c => c.Length == 480).Select(c => (double)c.Max(Math.Abs)).ToArray();
        return (peaks.Min(), peaks.Max());
    }

    /// <summary>Receives a steady tone while something is changed 60 times a second, and leaves out how it begins.</summary>
    private static float[] While(ReceiverSettings settings, double tone, Func<ReceiverSettings, int, ReceiverSettings> change, int block = 4000, int steps = 60)
    {
        var iq = Transmit(settings.Mode, tone, Rate, 0.5 + steps * block / (double)Rate, settings.Offset);
        var receiver = new Receiver(Rate, 48000, settings);
        receiver.Process(iq.AsSpan(0, Rate));
        var sound = new List<float>();
        for (int n = 0; n < steps; n++)
        {
            receiver.Settings = change(settings, n);
            sound.AddRange(receiver.Process(iq.AsSpan(Rate + 2 * n * block, 2 * block)));
        }
        return [.. sound];
    }

    [Theory]
    [InlineData(DemodMode.Usb, 1800, 2800)]
    [InlineData(DemodMode.Digu, 1500, 3900)]
    [InlineData(DemodMode.Cw, 100, 250)]
    [InlineData(DemodMode.Am, 3000, 5000)]
    [InlineData(DemodMode.Sam, 3000, 5000)]
    [InlineData(DemodMode.Nfm, 5000, 6250)]
    [InlineData(DemodMode.Wfm, 80e3, 100e3)]
    public void Dragging_a_filter_is_not_heard(DemodMode mode, double narrow, double wide)
    {
        double tone = mode == DemodMode.Cw ? 700 : 1000;
        foreach (int block in new[] { 4000, 333 })
        {
            var sound = While(ReceiverSettings.For(mode) with { Offset = 20e3, Stereo = false }, tone, (s, n) =>
            {
                double at = narrow + (wide - narrow) * Math.Abs(n % 20 - 10) / 10;
                return s with { FilterHigh = at, FilterLow = s.FilterLow < 0 ? -at : s.FilterLow };
            }, block, 60 * 4000 / block);
            double click = Click(sound, tone);
            var (least, most) = Peaks(sound);
            Assert.True(click < 0.01 && least > 0.93 * most, $"click {click:0.0000}, {least:0.000} to {most:0.000}");
        }
    }

    [Fact]
    public void A_much_wider_filter_makes_no_click()
    {
        // This needs a higher rate inside, so there is a short pause. The volume must be the same after it.
        foreach (int block in new[] { 24000, 4000, 500 })
        {
            var sound = While(ReceiverSettings.For(DemodMode.Usb) with { Offset = 20e3 }, 1000, (s, n) => n * block < 24000 ? s : s with { FilterHigh = 12000, AudioCutoff = 9000 }, block, 72000 / block);
            Assert.InRange(sound.Length, 14300, 14500);
            Assert.True(Click(sound, 1000) < 0.02, $"click {Click(sound, 1000):0.0000} in blocks of {block}");
            Assert.True(sound.Count(v => v == 0) < 48 * 30);
            Assert.InRange(Peaks(sound[^4800..]).Least, 0.33, 0.37);
        }
    }

    [Fact]
    public void The_filter_that_was_dragged_is_as_good_as_a_new_one()
    {
        var iq = Transmit(DemodMode.Usb, 2000, Rate, 0.8, 0, 0.1);
        var settings = ReceiverSettings.For(DemodMode.Usb) with { Agc = false, FilterHigh = 1500 };
        double Left(Receiver receiver) => Tone(Receive(receiver, iq), 48000).Amplitude;
        var dragged = new Receiver(Rate, 48000, settings with { FilterHigh = 9000 });
        dragged.Process(iq);
        dragged.Settings = settings;
        Assert.True(Left(dragged) < 0.1 / 1000 && Left(new(Rate, 48000, settings)) < 0.1 / 1000);
        dragged.Settings = settings with { FilterHigh = 2800 };
        Assert.Equal(0.1, Left(dragged), 0.003);
    }

    [Theory]
    [InlineData(DemodMode.Usb)]
    [InlineData(DemodMode.Cw)]
    public void A_short_pulse_does_not_silence_a_station(DemodMode mode)
    {
        foreach (double milliseconds in new[] { 0.05, 1, 5 })
        {
            var iq = Transmit(mode, 1000, Rate, 1.5, 0, 0.002);
            for (int n = Rate; n < Rate * (1 + milliseconds / 1000); n++) iq[2 * n] += 0.9f;
            var sound = Receive(new Receiver(Rate, 48000, ReceiverSettings.For(mode)), iq);
            // For a tenth of a second, 120 ms later. The narrow filter of CW rings for longer.
            int from = 48 * (mode == DemodMode.Cw ? 1200 : 1120);
            var (least, most) = Peaks(sound[from..(from + 4800)]);
            Assert.True(least > 0.3 && most < 0.4, $"{milliseconds} ms: {least:0.000} to {most:0.000}");
        }
    }

    [Fact]
    public void The_volume_still_comes_back_slowly_after_a_strong_station()
    {
        float[] iq = [.. Transmit(DemodMode.Usb, 1000, Rate, 0.5, 0, 0.5), .. Transmit(DemodMode.Usb, 1000, Rate, 1, 0, 0.005)];
        var sound = Receive(new Receiver(Rate, 48000, ReceiverSettings.For(DemodMode.Usb)), iq);
        // After 500 ms the volume has come back by a factor of e.
        Assert.InRange(Peaks(sound[(48 * 990)..(48 * 1010)]).Most, 0.0075, 0.0125);
    }

    [Fact]
    public void Fm_beside_the_carrier_has_no_constant_offset()
    {
        foreach (double off in new[] { 0.0, 1500, -2500 })
        {
            var receiver = new Receiver(Rate, 48000, ReceiverSettings.For(DemodMode.Nfm) with { Offset = 10e3 - off });
            var sound = Receive(receiver, Transmit(DemodMode.Nfm, 1000, Rate, 1, 10e3, deviation: 2000));
            Assert.InRange(sound[24000..].Average(), -0.005, 0.005);
            Assert.Equal(0.4, Tone(sound, 48000).Amplitude, 0.02);
        }
        // Not after the squelch opens either: the first tenth of a second is about as steady as the rest.
        var squelched = new Receiver(Rate, 48000, ReceiverSettings.For(DemodMode.Nfm) with { Offset = 8000, Squelch = -40 });
        float[] later = [.. new float[Rate], .. Transmit(DemodMode.Nfm, 1000, Rate, 0.5, 10e3, deviation: 2000)];
        var heard = Receive(squelched, later);
        Assert.InRange(heard[(48 * 520)..(48 * 570)].Average(), -0.05, 0.05);
    }

    [Theory]
    [InlineData(DemodMode.Usb)]
    [InlineData(DemodMode.Nfm)]
    [InlineData(DemodMode.Raw)]
    [InlineData(DemodMode.Wfm)]
    public void There_is_silence_beyond_what_is_received(DemodMode mode)
    {
        // By the samples alone, this is the same as the station at 50 kHz.
        var iq = Transmit(mode, 1000, Rate, 0.5, 50e3);
        foreach (double wrong in new[] { 50e3 - Rate, 50e3 + Rate })
        {
            var receiver = new Receiver(Rate, 48000, ReceiverSettings.For(mode) with { Offset = 50e3 });
            Assert.True(Peaks(Receive(receiver, iq)[^4800..]).Least > 0.05);
            receiver.Settings = receiver.Settings with { Offset = wrong };
            var sound = Receive(receiver, iq);
            Assert.All(sound[^4800..], v => Assert.Equal(0, v));
            Assert.False(receiver.SquelchOpen);
            Assert.True(receiver.SignalLevel < -100);
            // And back
            receiver.Settings = receiver.Settings with { Offset = 50e3 };
            Assert.True(Peaks(Receive(receiver, iq)[^4800..]).Least > 0.05);
            Assert.True(receiver.SquelchOpen);

            Assert.All(Receive(new(Rate, 48000, receiver.Settings with { Offset = wrong }), iq), v => Assert.Equal(0, v));
        }
    }

    [Fact]
    public void Half_a_filter_beyond_the_edge_does_not_hear_the_other_end()
    {
        // The upper part of the filter lies beyond. A station at the lowest end would come in there.
        var settings = ReceiverSettings.For(DemodMode.Digu) with { Offset = Rate / 2.0 - 2000 };
        var wrong = Transmit(DemodMode.Digu, 0.01, Rate, 0.8, -Rate / 2.0 + 500);
        var right = Transmit(DemodMode.Digu, 1000, Rate, 0.8, settings.Offset);
        Assert.True(Tone(Receive(new(Rate, 48000, settings), wrong), 48000).Amplitude < 0.0001);
        Assert.Equal(0.1, Tone(Receive(new(Rate, 48000, settings), right), 48000).Amplitude, 0.003);
    }

    [Fact]
    public void Another_mode_begins_and_ends_softly()
    {
        // From two channels to one and back, in blocks shorter than the fading.
        var iq = Transmit(DemodMode.Usb, 1000, Rate, 1.2, 20e3);
        var receiver = new Receiver(Rate, 48000, ReceiverSettings.For(DemodMode.Raw) with { Offset = 20e3 });
        var usb = ReceiverSettings.For(DemodMode.Usb) with { Offset = 20e3, Agc = false };
        var sound = new List<float>();
        for (int n = 0; n < iq.Length / 600; n++)
        {
            receiver.Settings = n is > 200 and < 500 ? usb : ReceiverSettings.For(DemodMode.Raw) with { Offset = 20e3 };
            var part = receiver.Process(iq.AsSpan(n * 600, 600));
            for (int i = 0; i < part.Length; i += receiver.Channels) sound.Add(part[i]);
        }
        Assert.InRange(sound.Count, 48000 * 1.19, 48000 * 1.21);
        Assert.True(Click([.. sound[4800..]], 1000) < 0.003, $"click {Click([.. sound[4800..]], 1000):0.0000}");
        Assert.Equal(0.1, Peaks([.. sound[24000..28800]]).Least, 0.003);
    }

    [Fact]
    public void A_change_that_is_taken_back_at_once_makes_no_click()
    {
        var sound = While(ReceiverSettings.For(DemodMode.Usb), 1000, (s, n) => n % 40 == 20 ? s with { AudioCutoff = 3000 } : s, 240, 1000);
        Assert.True(Click(sound, 1000) < 0.02, $"click {Click(sound, 1000):0.0000}");
        Assert.True(Peaks(sound).Least > 0.2);
    }
}
