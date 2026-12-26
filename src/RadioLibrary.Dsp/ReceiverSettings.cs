namespace RadioLibrary.Dsp;

public enum DemodMode
{
    Am,
    /// <summary>AM against a carrier of its own that follows the received one. It stays clear when the carrier fades.</summary>
    Sam,
    /// <summary>Narrow FM: two-way radio, amateur VHF, weather radio.</summary>
    Nfm,
    /// <summary>Broadcast FM, in stereo and with RDS.</summary>
    Wfm,
    Usb,
    Lsb,
    /// <summary>Morse, heard at <see cref="ReceiverSettings.CwPitch"/>.</summary>
    Cw,
    /// <summary>Both sidebands without a carrier.</summary>
    Dsb,
    /// <summary>Upper sideband for data decoders: a wide, flat filter, and a volume that stays put.</summary>
    Digu,
    /// <summary>Lower sideband for data decoders.</summary>
    Digl,
    /// <summary>No demodulation: the tuned and filtered I and Q, as two channels.</summary>
    Raw,
}

/// <summary>
/// What a <see cref="Receiver"/> listens to, and how. Settings do not change; make new ones from the old:
/// <c>receiver.Settings = receiver.Settings with { Offset = 12500 }</c>.
/// </summary>
public sealed record ReceiverSettings
{
    public DemodMode Mode { get; init; } = DemodMode.Nfm;

    /// <summary>In Hz, from the centre of the samples to the frequency listened to. Beyond half their rate there is silence.</summary>
    public double Offset { get; init; }

    /// <summary>In Hz from the tuned frequency, where the filter begins: -3000 for LSB.</summary>
    public double FilterLow { get; init; } = -6250;

    /// <summary>In Hz from the tuned frequency, where the filter ends.</summary>
    public double FilterHigh { get; init; } = 6250;

    /// <summary>In Hz, the highest sound. Limited by the rate of the sound. RAW goes by its filter instead.</summary>
    public double AudioCutoff { get; init; } = 3400;

    /// <summary>In Hz, the swing of an FM signal that gives full volume.</summary>
    public double Deviation { get; init; } = 5000;

    /// <summary>In microseconds, with FM. Broadcasts have 75 in the Americas and South Korea, and 50 elsewhere. 0 is none.</summary>
    public double DeEmphasis { get; init; }

    /// <summary>With WFM, gives two channels. They are the same while a station sends in mono.</summary>
    public bool Stereo { get; init; } = true;

    /// <summary>How many channels of sound come out: 2 for WFM in stereo and for RAW, otherwise 1.</summary>
    public int Channels => Mode == DemodMode.Raw || Mode == DemodMode.Wfm && Stereo ? 2 : 1;

    /// <summary>In Hz.</summary>
    public double CwPitch { get; init; } = 700;

    /// <summary>Evens out the volume of SSB, CW and DSB. AM and SAM are always as loud as its modulation is deep, and FM needs none.</summary>
    public bool Agc { get; init; } = true;

    /// <summary>In dB, a fixed volume for the modes that <see cref="Agc"/> is for, while it is off, and for RAW.</summary>
    public double Gain { get; init; }

    /// <summary>In milliseconds, how slowly the volume comes back after a strong signal.</summary>
    public double AgcDecay { get; init; } = 500;

    /// <summary>In dB, how far the automatic volume may go up. Less leaves pauses quieter.</summary>
    public double AgcMaxGain { get; init; } = 90;

    /// <summary>In dB, the level in the filter below which there is silence. NaN is always open.</summary>
    public double Squelch { get; init; } = double.NaN;

    // ── Against noise ──

    /// <summary>In dB over the mean strength of all samples, from where a short pulse is cut out: 12 to 20. NaN is off.</summary>
    /// <remarks>It works on all that is received, before the filter, and helps against sparks and electric fences.</remarks>
    public double NoiseBlanker { get; init; } = double.NaN;

    /// <summary>From 0, off, to 1: how far steady noise is turned down. 1 is 24 dB. Not for DIGU, DIGL and RAW.</summary>
    /// <remarks>It is made for voices. It takes a steady tone for noise after a while, and delays the sound by 16 to 32 ms.</remarks>
    public double NoiseReduction { get; init; }

    /// <summary>Finds tones that stand still, such as carriers, and takes them out. Not for CW, DIGU, DIGL and RAW, where they are wanted.</summary>
    /// <remarks>It takes about half a second. Long notes in music go too.</remarks>
    public bool AutoNotch { get; init; }

    /// <summary>In Hz in the sound, the tones to take out in any mode but RAW.</summary>
    public IReadOnlyList<double> Notches { get; init; } = [];

    /// <summary>In Hz, how much goes with each tone.</summary>
    public double NotchWidth { get; init; } = 40;

    /// <summary>In Hz, below which the sound is cut off. 0 is off. Not for RAW.</summary>
    public double LowCut { get; init; }

    /// <summary>Ranges of the sound to make louder or softer. Not for RAW.</summary>
    public IReadOnlyList<EqBand> Equalizer { get; init; } = [];

    /// <summary>With NFM, there is silence unless this tone or code is sent. What lies below 300 Hz is cut off too. Null hears all.</summary>
    /// <remarks>It takes about half a second to open. <see cref="Squelch"/> counts as well.</remarks>
    public SubTone? ToneSquelch { get; init; }

    /// <summary>These settings, with all that belongs to the listener and not to the mode or the station taken from others.</summary>
    /// <remarks>That is the squelch, the pitch of CW, and what is done against noise.</remarks>
    public ReceiverSettings WithComfortOf(ReceiverSettings other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return this with
        {
            Squelch = other.Squelch, CwPitch = other.CwPitch, NoiseBlanker = other.NoiseBlanker, NoiseReduction = other.NoiseReduction, AutoNotch = other.AutoNotch,
            Notches = other.Notches, NotchWidth = other.NotchWidth, LowCut = other.LowCut, Equalizer = other.Equalizer, ToneSquelch = other.ToneSquelch,
        };
    }

    internal bool IsForData => Mode is DemodMode.Digu or DemodMode.Digl or DemodMode.Raw;
    /// <summary>With a volume control that follows the signal: a whistle must be gone before that, or it turns the voice down.</summary>
    internal bool IsSideband => Mode is DemodMode.Usb or DemodMode.Lsb or DemodMode.Cw or DemodMode.Dsb or DemodMode.Digu or DemodMode.Digl;
    internal bool FindsTones => AutoNotch && !IsForData && Mode != DemodMode.Cw;

    /// <summary>The usual filter and sound for a mode.</summary>
    public static ReceiverSettings For(DemodMode mode) => mode switch
    {
        DemodMode.Am or DemodMode.Sam => new() { Mode = mode, FilterLow = -5000, FilterHigh = 5000, AudioCutoff = 5000 },
        DemodMode.Wfm => new() { Mode = mode, FilterLow = -100e3, FilterHigh = 100e3, AudioCutoff = 15000, Deviation = 75e3, DeEmphasis = 75 },
        DemodMode.Usb => new() { Mode = mode, FilterLow = 200, FilterHigh = 2800, AudioCutoff = 3400 },
        DemodMode.Lsb => new() { Mode = mode, FilterLow = -2800, FilterHigh = -200, AudioCutoff = 3400 },
        DemodMode.Cw => new() { Mode = mode, FilterLow = -250, FilterHigh = 250, AudioCutoff = 3400 },
        DemodMode.Dsb => new() { Mode = mode, FilterLow = -3000, FilterHigh = 3000, AudioCutoff = 3400 },
        DemodMode.Digu => new() { Mode = mode, FilterLow = 0, FilterHigh = 4000, AudioCutoff = 4500, Agc = false },
        DemodMode.Digl => new() { Mode = mode, FilterLow = -4000, FilterHigh = 0, AudioCutoff = 4500, Agc = false },
        DemodMode.Raw => new() { Mode = mode, FilterLow = -20000, FilterHigh = 20000, Agc = false },
        _ => new() { Mode = mode },
    };
}
