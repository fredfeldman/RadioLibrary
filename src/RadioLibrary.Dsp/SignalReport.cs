namespace RadioLibrary.Dsp;

/// <summary>What a signal is.</summary>
public enum SignalKind
{
    /// <summary>There is a signal, but it fits none of the others.</summary>
    Unknown,
    /// <summary>There is no signal.</summary>
    Noise,
    /// <summary>One steady tone, without anything on it.</summary>
    Carrier,
    Am,
    Dsb,
    Usb,
    Lsb,
    Nfm,
    Wfm,
    /// <summary>Morse.</summary>
    Cw,
    /// <summary>Data by switching a carrier on and off.</summary>
    Ook,
    /// <summary>Data by two tones.</summary>
    Fsk2,
    /// <summary>Data by four tones, such as DMR and P25.</summary>
    Fsk4,
    /// <summary>Two tones as close as can be: MSK, GMSK and the like.</summary>
    Msk,
    Bpsk,
    Qpsk,
    /// <summary>QPSK that turns by an eighth between symbols, such as TETRA.</summary>
    Pi4Qpsk,
    Psk8,
    /// <summary>16 or more points of different strength.</summary>
    Qam,
}

/// <summary>What <see cref="SignalAnalyzer"/> has found.</summary>
public sealed record SignalReport
{
    public SignalKind Kind { get; init; }

    /// <summary>From 0 to 1. An estimate from how clearly the signs show, and not a probability.</summary>
    public double Confidence { get; init; }

    /// <summary>The mode to listen with, or to feed a decoder from. Null if there is none to suggest.</summary>
    public DemodMode? Demodulator => Settings?.Mode;

    /// <summary>All of it, with the offset and filter that fit the signal: ready for <see cref="Receiver.Settings"/>.</summary>
    public ReceiverSettings? Settings { get; init; }

    /// <summary>In Hz from the centre of the samples, the middle of the signal.</summary>
    public double Offset { get; init; }

    /// <summary>In Hz, where 99 % of the signal is.</summary>
    public double Bandwidth { get; init; }

    /// <summary>In dB, within the bandwidth.</summary>
    public double SignalToNoise { get; init; }

    /// <summary>In symbols a second, for data. For Morse, in dots a second. Null if it could not be measured.</summary>
    public double? SymbolRate { get; init; }

    /// <summary>In Hz between neighbouring tones, for FSK and MSK.</summary>
    public double? Shift { get; init; }

    public bool IsData => Kind >= SignalKind.Ook;
}
