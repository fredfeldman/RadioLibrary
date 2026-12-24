using RadioLibrary.Dsp;

namespace RadioLibrary.Demo;

public sealed record AudioPreset(string Name, Func<AudioDisplay> Make)
{
    public override string ToString() => Name;

    public static IReadOnlyList<AudioPreset> All { get; } =
    [
        new("Third octaves", () => new AudioSpectrum()),
        new("Hi-fi blocks", () => new AudioSpectrum
        {
            DisplayStyle = AudioStyle.Segments, Bands = AudioBands.Even, BandCount = 32, Channels = AudioChannels.Both, LevelRange = 60, ReferenceLevel = -5,
        }),
        new("Receiver audio", () => new AudioSpectrum
        {
            DisplayStyle = AudioStyle.Filled, Bands = AudioBands.Full, FrequencyScale = FrequencyScale.Linear, MinimumFrequency = 1, MaximumFrequency = 4000,
            Coloring = AudioColoring.Solid, FilterLow = 300, FilterHigh = 2700, Markers = [new(700, "CW")], ShowPeakFrequency = true, FftSize = 8192,
        }),
        new("Music line", () => new AudioSpectrum
        {
            DisplayStyle = AudioStyle.Filled, Bands = AudioBands.Full, Coloring = AudioColoring.Frequency, Palette = RfPalette.Turbo, Slope = 3, FftSize = 16384,
            FftWindow = FftWindow.BlackmanHarris, ReleaseTime = 300, LineThickness = 2,
        }),
        new("3D surface", () => new AudioSpectrum3D { Bands = AudioBands.Full, Palette = RfPalette.Turbo, Slope = 3, FftSize = 8192 }),
        new("3D bars", () => new AudioSpectrum3D { SurfaceStyle = SurfaceStyle.Bars, LinesPerSecond = 10, DepthLines = 24, Skew = 0.6, LevelRange = 60, ReferenceLevel = -5 }),
    ];
}
