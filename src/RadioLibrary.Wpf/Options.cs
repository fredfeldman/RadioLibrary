namespace RadioLibrary;

/// <summary>Unit of the frequency labels.</summary>
public enum FrequencyUnit { Auto, Hz, KHz, MHz, GHz }

/// <summary>What the frequency labels count from.</summary>
public enum FrequencyAxisMode
{
    /// <summary>The frequency itself, plus <see cref="RfDisplay.FrequencyOffset"/>.</summary>
    Absolute,
    /// <summary>The distance to <see cref="RfDisplay.CenterFrequency"/>.</summary>
    RelativeToCenter,
    /// <summary>The distance to <see cref="RfDisplay.TunedFrequency"/>.</summary>
    RelativeToTuned,
}

public enum FrequencyAxisPlacement { None, Top, Bottom }

/// <summary>Where the first and last bin lie in the span.</summary>
public enum BinAlignment
{
    /// <summary>FFT output, DC in the middle: each bin is centred on its frequency.</summary>
    Centered,
    /// <summary>Sweeps and tuner scans: each bin starts at its frequency.</summary>
    Edge,
}

/// <summary>How several values become one: bins in a pixel, or frames in a waterfall line.</summary>
public enum Detector
{
    /// <summary>The strongest. Never hides a narrow signal.</summary>
    Peak,
    /// <summary>The mean of the dB values.</summary>
    Average,
    /// <summary>The weakest.</summary>
    Minimum,
    /// <summary>One of them, for a true look at the noise.</summary>
    Sample,
}

/// <summary>What dragging with the left button does.</summary>
public enum DragAction
{
    None,
    /// <summary>Moves the zoomed view inside the span.</summary>
    Pan,
    /// <summary>Moves <see cref="RfDisplay.TunedFrequency"/> with the mouse.</summary>
    Tune,
    /// <summary>Moves <see cref="RfDisplay.CenterFrequency"/>, so that the spectrum follows the mouse.</summary>
    Retune,
}

/// <summary>What the wheel does over the plot. With Ctrl it does the other of the two.</summary>
public enum WheelAction { None, Zoom, Tune }

public enum TraceStyle { Line, Filled, Bars, Dots }

public enum TraceColoring
{
    /// <summary><see cref="RfSpectrum.TraceBrush"/> and <see cref="RfSpectrum.FillBrush"/>.</summary>
    Solid,
    /// <summary>By level, from <see cref="RfDisplay.Palette"/>.</summary>
    Level,
}

public enum AveragingMode
{
    None,
    /// <summary>Averages dB. Smooth, but shows noise about 2.5 dB low.</summary>
    Log,
    /// <summary>Averages power. Right for measuring noise and wide signals.</summary>
    Power,
}

/// <summary>The side at which new waterfall lines come in.</summary>
public enum WaterfallDirection { NewestAtTop, NewestAtBottom }

public enum TimeAxisMode
{
    None,
    /// <summary>Age: the time before the newest line.</summary>
    Elapsed,
    LocalTime,
    Utc,
}

/// <summary>What an <see cref="AudioSpectrum"/> shows of stereo sound.</summary>
public enum AudioChannels
{
    /// <summary>The mean of all channels.</summary>
    Mix,
    Left,
    Right,
    /// <summary>Left and right apart, in two colours.</summary>
    Both,
}

public enum AudioStyle
{
    Bars,
    /// <summary>Bars of separate blocks, as on a hi-fi.</summary>
    Segments,
    Line,
    Filled,
}

/// <summary>Into what an <see cref="AudioSpectrum"/> divides the frequencies.</summary>
public enum AudioBands
{
    /// <summary>Every bin of the FFT, for a line. Bars are drawn as with <see cref="Even"/>.</summary>
    Full,
    /// <summary><see cref="AudioDisplay.BandCount"/> bands of the same width on the screen.</summary>
    Even,
    Octave,
    ThirdOctave,
    SixthOctave,
    TwelfthOctave,
}

public enum BandLevel
{
    /// <summary>All the power in the band, as a real-time analyser measures it. Pink noise is flat in octave bands.</summary>
    Power,
    /// <summary>The strongest bin in the band.</summary>
    Peak,
}

public enum FrequencyScale { Logarithmic, Linear }

/// <summary>Corrects levels for how loud the ear hears them.</summary>
public enum AudioWeighting { None, A, C }

public enum AudioColoring
{
    /// <summary>The brushes of the control.</summary>
    Solid,
    /// <summary>By level, from <see cref="AudioDisplay.Palette"/>.</summary>
    Level,
    /// <summary>By frequency, from <see cref="AudioDisplay.Palette"/>.</summary>
    Frequency,
}
