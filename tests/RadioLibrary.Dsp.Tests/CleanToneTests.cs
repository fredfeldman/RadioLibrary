using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

// Several classes, because xunit runs those side by side.
public abstract class CleanToneTests
{
    public static TheoryData<DemodMode, int> Everything(DemodMode[] modes)
    {
        var data = new TheoryData<DemodMode, int>();
        foreach (var mode in modes)
            foreach (int rate in new[] { 48000, 96000, 192000, 250000, 1024000, 2048000, 2400000 })
                if (mode != DemodMode.Wfm || rate >= 192000) data.Add(mode, rate);
        return data;
    }

    protected static void Clean(DemodMode mode, int rate)
    {
        double offset = mode == DemodMode.Wfm && rate < 1e6 ? 0 : rate * 0.21;
        var receiver = new Receiver(rate, 48000, ReceiverSettings.For(mode) with { Offset = offset, DeEmphasis = 0, Stereo = false });
        var sound = Receive(receiver, Transmit(mode, 1000, rate, 0.8, offset));
        // The end may come one sample of the lowered rate later, which is several of the sound.
        Assert.InRange(sound.Length, 48000 * 0.76, 48000 * 0.8 + 8);
        var (hz, amplitude, purity) = Tone(sound, 48000);
        Assert.Equal(mode == DemodMode.Cw ? 700 : 1000, hz, 3.0);
        double expected = mode switch { DemodMode.Am or DemodMode.Sam or DemodMode.Nfm or DemodMode.Wfm => 0.5, DemodMode.Dsb => 0.5, DemodMode.Digu or DemodMode.Digl => 0.1, _ => 0.35 };
        if (mode != DemodMode.Dsb) Assert.InRange(amplitude, expected * 0.95, expected * 1.05);
        // The envelope of DSB swings with the sound, so its automatic volume does too.
        Assert.True(purity > (mode == DemodMode.Dsb ? 25 : 45), $"{purity:0.0} dB");
        Assert.InRange(receiver.SignalLevel, mode == DemodMode.Dsb ? -25 : -21, -18);
    }
}

public class CleanAmTests : CleanToneTests
{
    public static TheoryData<DemodMode, int> Cases => Everything([DemodMode.Am, DemodMode.Sam, DemodMode.Dsb]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_tone_comes_out_clean_at_any_rate(DemodMode mode, int rate) => Clean(mode, rate);
}

public class CleanFmTests : CleanToneTests
{
    public static TheoryData<DemodMode, int> Cases => Everything([DemodMode.Nfm, DemodMode.Wfm]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_tone_comes_out_clean_at_any_rate(DemodMode mode, int rate) => Clean(mode, rate);
}

public class CleanSsbTests : CleanToneTests
{
    public static TheoryData<DemodMode, int> Cases => Everything([DemodMode.Usb, DemodMode.Lsb, DemodMode.Cw, DemodMode.Digu, DemodMode.Digl]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_tone_comes_out_clean_at_any_rate(DemodMode mode, int rate) => Clean(mode, rate);
}
