namespace RadioLibrary.Demo;

/// <summary>A use of the controls: a band to receive, and the options that suit it.</summary>
public sealed record Preset(string Name, double Center, SimulatedRadio Radio, Action<RfSpectrum, RfWaterfall> Set)
{
    public override string ToString() => Name;

    public static IReadOnlyList<Preset> All { get; } =
    [
        new("FM receiver", 98.0e6, new(98.0e6, 2.4e6, 4096, -105,
        [
            new(-900e3, 130e3, -72, 1, 25e3), new(-500e3, 150e3, -52, 1, 30e3), new(-100e3, 150e3, -60, 1, 30e3),
            new(300e3, 160e3, -46, 1, 35e3), new(900e3, 140e3, -80, 1, 25e3), new(620e3, 2e3, -85),
        ]), (s, w) =>
        {
            s.ReferenceLevel = -20; s.LevelRange = 100; s.ShowMaxHold = true; s.MaxHoldDecay = 12;
            s.TunedFrequency = 98.3e6; s.PassbandLow = -100e3; s.PassbandHigh = 100e3; s.TuningStep = 100e3;
            s.Bands = [new(98.4e6, 98.75e6, "Quiet")];
            s.Markers = [new(97.5e6, "Radio One"), new(98.3e6, "Classic")];
            w.ReferenceLevel = -40; w.LevelRange = 75;
        }),

        new("HF voice", 14.2e6, new(14.2e6, 96e3, 4096, -120,
        [
            new(-30e3, 2400, -88, 0.6, 150), new(-12e3, 2500, -76, 0.7, 150), new(4e3, 2400, -95, 0.5, 150),
            new(18e3, 2600, -70, 0.55, 150), new(36e3, 60, -90, 0.8), new(-44e3, 40, -84),
        ]), (s, w) =>
        {
            s.LevelUnit = w.LevelUnit = "dBm"; s.AutoLevel = w.AutoLevel = true; s.LevelRange = 80; w.LevelRange = 55; w.AutoLevelMargin = 2;
            s.Averaging = AveragingMode.Log; s.AverageCount = 4; s.TraceStyle = TraceStyle.Line; s.TraceColoring = TraceColoring.Level;
            s.FrequencyUnit = FrequencyUnit.KHz; s.TunedFrequency = 14.2168e6; s.PassbandLow = 0; s.PassbandHigh = 2800; s.TuningStep = 100;
            s.WheelAction = w.WheelAction = WheelAction.Tune; s.Threshold = -100;
            w.LinesPerSecond = 15; w.LineDetector = Detector.Average; w.Direction = WaterfallDirection.NewestAtBottom; w.TimeAxis = TimeAxisMode.Utc;
        }),

        new("Satellite band", 1200e6, new(1200e6, 500e6, 2000, -62,
        [
            new(-200e6, 33e6, -46), new(-160e6, 33e6, -45), new(-120e6, 27e6, -49), new(-85e6, 5e6, -52), new(-74e6, 3e6, -54),
            new(-20e6, 36e6, -44), new(40e6, 30e6, -47), new(110e6, 8e6, -50), new(124e6, 8e6, -51), new(190e6, 36e6, -45),
        ]), (s, w) =>
        {
            s.BinAlignment = w.BinAlignment = BinAlignment.Edge; s.FrequencyOffset = 9750e6;
            s.ReferenceLevel = -35; s.LevelRange = 35; s.LevelUnit = w.LevelUnit = "dBm";
            s.Averaging = AveragingMode.Power; s.AverageCount = 20; s.PeakLabelCount = 5; s.PeakMinimum = 6; s.ShowNoiseFloor = true;
            s.ClickToTune = w.ClickToTune = false;
            w.ReferenceLevel = -40; w.LevelRange = 28; w.Palette = RfPalette.Viridis; w.LineHeight = 3; w.LinesPerSecond = 4; w.TimeAxis = TimeAxisMode.Elapsed; w.ShowGrid = true;
        }),

        new("Narrow band", 2000, new(2000, 4000, 512, -80,
        [
            new(-1300, 20, -25), new(-600, 20, -35), new(100, 20, -45, 0.5), new(500, 60, -40, 0.6, 40), new(1100, 20, -55),
        ]), (s, w) =>
        {
            s.TraceStyle = TraceStyle.Bars; s.TraceColoring = TraceColoring.Level; s.Palette = w.Palette = RfPalette.Turbo; s.BarWidth = 8;
            s.ReferenceLevel = -10; s.LevelRange = 80; s.FrequencyUnit = FrequencyUnit.Hz;
            s.ShowMaxHold = true; s.MaxHoldDecay = 20; s.DragAction = w.DragAction = DragAction.None;
            w.ReferenceLevel = -20; w.LevelRange = 60; w.LineHeight = 2; w.TimeAxis = TimeAxisMode.None;
        }),

        // A receiver whose filters show: turn FlattenNoise off to see them.
        new("Uneven receiver", 145e6, new(145e6, 2.4e6, 4096, -100,
        [
            new(-800e3, 12e3, -70), new(-350e3, 12e3, -78, 0.6), new(-60e3, 200e3, -82), new(420e3, 12e3, -60, 0.7), new(900e3, 25e3, -72),
        ], x => 5 * x + 4 * Math.Cos(x * 5) - 22 * Math.Pow(Math.Max(0, Math.Abs(x) - 0.85) / 0.15, 2)), (s, w) =>
        {
            s.ReferenceLevel = -40; s.LevelRange = 90; s.Averaging = AveragingMode.Log; s.AverageCount = 6; s.FlattenNoise = true; s.ShowNoiseFloor = true; s.PeakLabelCount = 4;
            w.ReferenceLevel = -60; w.LevelRange = 60; w.FlattenNoise = true;
        }),
    ];
}
