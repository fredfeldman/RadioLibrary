using System.ComponentModel;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using RadioLibrary.Dsp;

namespace RadioLibrary;

public abstract partial class AudioDisplay
{
    private protected enum Change
    {
        None,
        Drawing,
        /// <summary>The bands or their levels mean something else: start again.</summary>
        Analysis,
    }

    private protected static DependencyProperty Register<TOwner, T>(string name, T value, Change change = Change.Drawing, Predicate<T>? valid = null, bool twoWay = false,
        CoerceValueCallback? coerce = null) where TOwner : AudioDisplay
    {
        var flags = change == Change.None ? FrameworkPropertyMetadataOptions.None : FrameworkPropertyMetadataOptions.AffectsRender;
        if (twoWay) flags |= FrameworkPropertyMetadataOptions.BindsTwoWayByDefault;
        return DependencyProperty.Register(name, typeof(T), typeof(TOwner),
            new FrameworkPropertyMetadata(value, flags, change == Change.Analysis ? (d, _) => ((AudioDisplay)d)._analysis = null : null, coerce),
            valid is null ? null : v => valid((T)v));
    }

    private static DependencyProperty Register<T>(string name, T value, Change change = Change.Drawing, Predicate<T>? valid = null, bool twoWay = false) =>
        Register<AudioDisplay, T>(name, value, change, valid, twoWay);

    private protected static Brush Solid(byte a, byte r, byte g, byte b) => RfDisplay.Solid(a, r, g, b);

    private protected T Get<T>(DependencyProperty property) => (T)GetValue(property);

    // ── Data ──

    public static readonly DependencyProperty FeedProperty = DependencyProperty.Register(nameof(Feed), typeof(AudioFeed), typeof(AudioDisplay),
        new PropertyMetadata(null, (d, e) =>
        {
            (e.OldValue as AudioFeed)?.Displays.Detach((AudioDisplay)d);
            (e.NewValue as AudioFeed)?.Displays.Attach((AudioDisplay)d);
        }));
    /// <summary>Where sound comes from, for a view model. Or call <see cref="Push(ReadOnlySpan{float}, int, int)"/>.</summary>
    [Category("Data")] public AudioFeed? Feed { get => Get<AudioFeed?>(FeedProperty); set => SetValue(FeedProperty, value); }

    public static readonly DependencyProperty IsPausedProperty = Register(nameof(IsPaused), false, Change.None);
    /// <summary>Drops what comes in, and keeps the picture.</summary>
    [Category("Data")] public bool IsPaused { get => Get<bool>(IsPausedProperty); set => SetValue(IsPausedProperty, value); }

    public static readonly DependencyProperty SampleRateProperty = Register(nameof(SampleRate), 48000, Change.Analysis, v => v > 0);
    [Category("Data")] public int SampleRate { get => Get<int>(SampleRateProperty); set => SetValue(SampleRateProperty, value); }

    public static readonly DependencyProperty ChannelCountProperty = Register(nameof(ChannelCount), 1, Change.Analysis, v => v is >= 1 and <= 32);
    /// <summary>In the sound that comes in: 2 for stereo.</summary>
    [Category("Data")] public int ChannelCount { get => Get<int>(ChannelCountProperty); set => SetValue(ChannelCountProperty, value); }

    public static readonly DependencyProperty ChannelsProperty = Register(nameof(Channels), AudioChannels.Mix, Change.Analysis);
    /// <summary>What to show of stereo sound. Mono looks the same with each.</summary>
    [Category("Data")] public AudioChannels Channels { get => Get<AudioChannels>(ChannelsProperty); set => SetValue(ChannelsProperty, value); }

    // ── Analysis ──

    public static readonly DependencyProperty FftSizeProperty = Register(nameof(FftSize), 4096, Change.Analysis, v => v is >= 64 and <= 131072 && BitOperations.IsPow2(v));
    /// <summary>A power of two. Larger tells low tones apart, and is slower to follow: 4096 at 48 kHz gives 12 Hz and 85 ms.</summary>
    [Category("Analysis")] public int FftSize { get => Get<int>(FftSizeProperty); set => SetValue(FftSizeProperty, value); }

    public static readonly DependencyProperty FftWindowProperty = Register(nameof(FftWindow), FftWindow.Hann, Change.Analysis);
    [Category("Analysis")] public FftWindow FftWindow { get => Get<FftWindow>(FftWindowProperty); set => SetValue(FftWindowProperty, value); }

    public static readonly DependencyProperty FramesPerSecondProperty = Register(nameof(FramesPerSecond), 30.0, Change.None, v => v is >= 1 and <= 240);
    /// <summary>Spectra per second of sound. They overlap as far as <see cref="FftSize"/> asks.</summary>
    [Category("Analysis")] public double FramesPerSecond { get => Get<double>(FramesPerSecondProperty); set => SetValue(FramesPerSecondProperty, value); }

    public static readonly DependencyProperty BandsProperty = Register(nameof(Bands), AudioBands.ThirdOctave, Change.Analysis);
    [Category("Analysis")] public AudioBands Bands { get => Get<AudioBands>(BandsProperty); set => SetValue(BandsProperty, value); }

    public static readonly DependencyProperty BandCountProperty = Register(nameof(BandCount), 48, Change.Analysis, v => v is >= 1 and <= 2048);
    /// <summary>With <see cref="AudioBands.Even"/>.</summary>
    [Category("Analysis")] public int BandCount { get => Get<int>(BandCountProperty); set => SetValue(BandCountProperty, value); }

    public static readonly DependencyProperty BandLevelProperty = Register(nameof(BandLevel), BandLevel.Power, Change.Analysis);
    [Category("Analysis")] public BandLevel BandLevel { get => Get<BandLevel>(BandLevelProperty); set => SetValue(BandLevelProperty, value); }

    public static readonly DependencyProperty WeightingProperty = Register(nameof(Weighting), AudioWeighting.None, Change.Analysis);
    [Category("Analysis")] public AudioWeighting Weighting { get => Get<AudioWeighting>(WeightingProperty); set => SetValue(WeightingProperty, value); }

    public static readonly DependencyProperty SlopeProperty = Register(nameof(Slope), 0.0, Change.Analysis, RfDisplay.Finite);
    /// <summary>In dB per octave, turned around 1 kHz. 3 to 4.5 makes music look level with <see cref="AudioBands.Full"/>.</summary>
    [Category("Analysis")] public double Slope { get => Get<double>(SlopeProperty); set => SetValue(SlopeProperty, value); }

    // ── Movement ──

    public static readonly DependencyProperty AttackTimeProperty = Register(nameof(AttackTime), 0.0, Change.None, RfDisplay.NotNegative);
    /// <summary>In milliseconds, to rise 63% of the way. 0 is at once.</summary>
    [Category("Movement")] public double AttackTime { get => Get<double>(AttackTimeProperty); set => SetValue(AttackTimeProperty, value); }

    public static readonly DependencyProperty ReleaseTimeProperty = Register(nameof(ReleaseTime), 150.0, Change.None, RfDisplay.NotNegative);
    /// <summary>In milliseconds, to fall 63% of the way. 0 is at once.</summary>
    [Category("Movement")] public double ReleaseTime { get => Get<double>(ReleaseTimeProperty); set => SetValue(ReleaseTimeProperty, value); }

    // ── Axes ──

    public static readonly DependencyProperty MinimumFrequencyProperty = Register(nameof(MinimumFrequency), 20.0, Change.Analysis, RfDisplay.Positive);
    /// <summary>In Hz.</summary>
    [Category("Axes")] public double MinimumFrequency { get => Get<double>(MinimumFrequencyProperty); set => SetValue(MinimumFrequencyProperty, value); }

    public static readonly DependencyProperty MaximumFrequencyProperty = Register(nameof(MaximumFrequency), 20000.0, Change.Analysis, RfDisplay.Positive);
    /// <summary>In Hz. Half the sample rate limits it.</summary>
    [Category("Axes")] public double MaximumFrequency { get => Get<double>(MaximumFrequencyProperty); set => SetValue(MaximumFrequencyProperty, value); }

    public static readonly DependencyProperty FrequencyScaleProperty = Register(nameof(FrequencyScale), FrequencyScale.Logarithmic, Change.Analysis);
    /// <summary>Logarithmic for music, linear for the few kHz of a radio channel.</summary>
    [Category("Axes")] public FrequencyScale FrequencyScale { get => Get<FrequencyScale>(FrequencyScaleProperty); set => SetValue(FrequencyScaleProperty, value); }

    public static readonly DependencyProperty ShowFrequencyAxisProperty = Register(nameof(ShowFrequencyAxis), true);
    [Category("Axes")] public bool ShowFrequencyAxis { get => Get<bool>(ShowFrequencyAxisProperty); set => SetValue(ShowFrequencyAxisProperty, value); }

    public static readonly DependencyProperty AxisWidthProperty = Register(nameof(AxisWidth), 56.0, valid: RfDisplay.NotNegative);
    /// <summary>Room at the left for levels. 0 hides them.</summary>
    [Category("Axes")] public double AxisWidth { get => Get<double>(AxisWidthProperty); set => SetValue(AxisWidthProperty, value); }

    public static readonly DependencyProperty ShowGridProperty = Register(nameof(ShowGrid), true);
    [Category("Axes")] public bool ShowGrid { get => Get<bool>(ShowGridProperty); set => SetValue(ShowGridProperty, value); }

    // ── Level ──

    public static readonly DependencyProperty ReferenceLevelProperty = Register(nameof(ReferenceLevel), 0.0, valid: RfDisplay.Finite);
    /// <summary>In dB, the top of the scale. A sine at full scale is 0.</summary>
    [Category("Level")] public double ReferenceLevel { get => Get<double>(ReferenceLevelProperty); set => SetValue(ReferenceLevelProperty, value); }

    public static readonly DependencyProperty LevelRangeProperty = Register(nameof(LevelRange), 80.0, valid: RfDisplay.Positive);
    /// <summary>In dB, from the top of the scale to the bottom.</summary>
    [Category("Level")] public double LevelRange { get => Get<double>(LevelRangeProperty); set => SetValue(LevelRangeProperty, value); }

    public static readonly DependencyProperty LevelStepProperty = Register(nameof(LevelStep), 0.0, valid: RfDisplay.NotNegative);
    /// <summary>In dB between grid lines. 0 fits them to the height, as does a step too small to draw.</summary>
    [Category("Level")] public double LevelStep { get => Get<double>(LevelStepProperty); set => SetValue(LevelStepProperty, value); }

    public static readonly DependencyProperty LevelOffsetProperty = Register(nameof(LevelOffset), 0.0, Change.Analysis, RfDisplay.Finite);
    /// <summary>In dB, added to all levels: a calibration.</summary>
    [Category("Level")] public double LevelOffset { get => Get<double>(LevelOffsetProperty); set => SetValue(LevelOffsetProperty, value); }

    public static readonly DependencyProperty LevelUnitProperty = Register(nameof(LevelUnit), "dBFS");
    /// <summary>A label only.</summary>
    [Category("Level")] public string LevelUnit { get => Get<string>(LevelUnitProperty); set => SetValue(LevelUnitProperty, value); }

    // ── Marks ──

    public static readonly DependencyProperty FilterLowProperty = Register(nameof(FilterLow), double.NaN, valid: RfDisplay.FiniteOrNaN);
    /// <summary>In Hz. With <see cref="FilterHigh"/>, shades what the receiver's audio filter cuts off. NaN shades nothing.</summary>
    [Category("Marks")] public double FilterLow { get => Get<double>(FilterLowProperty); set => SetValue(FilterLowProperty, value); }

    public static readonly DependencyProperty FilterHighProperty = Register(nameof(FilterHigh), double.NaN, valid: RfDisplay.FiniteOrNaN);
    /// <summary>In Hz.</summary>
    [Category("Marks")] public double FilterHigh { get => Get<double>(FilterHighProperty); set => SetValue(FilterHighProperty, value); }

    public static readonly DependencyProperty MarkersProperty = Register<IEnumerable<RfMarker>?>(nameof(Markers), null);
    /// <summary>Named frequencies: a CW pitch, a notch, the tones of a modem.</summary>
    [Category("Marks")] public IEnumerable<RfMarker>? Markers { get => Get<IEnumerable<RfMarker>?>(MarkersProperty); set => SetValue(MarkersProperty, value); }

    public static readonly DependencyProperty ShowPeakFrequencyProperty = Register(nameof(ShowPeakFrequency), false);
    /// <summary>Writes <see cref="PeakFrequency"/> in the corner.</summary>
    [Category("Marks")] public bool ShowPeakFrequency { get => Get<bool>(ShowPeakFrequencyProperty); set => SetValue(ShowPeakFrequencyProperty, value); }

    public static readonly DependencyProperty ShowCursorProperty = Register(nameof(ShowCursor), true);
    /// <summary>A line and a readout under the mouse.</summary>
    [Category("Marks")] public bool ShowCursor { get => Get<bool>(ShowCursorProperty); set => SetValue(ShowCursorProperty, value); }

    private static readonly DependencyPropertyKey PeakFrequencyKey = DependencyProperty.RegisterReadOnly(nameof(PeakFrequency), typeof(double), typeof(AudioDisplay), new PropertyMetadata(double.NaN));
    public static readonly DependencyProperty PeakFrequencyProperty = PeakFrequencyKey.DependencyProperty;
    /// <summary>In Hz, the strongest tone in view, to a fraction of a bin. NaN when nothing reaches the scale.</summary>
    public double PeakFrequency => Get<double>(PeakFrequencyProperty);

    // ── Look ──

    public static readonly DependencyProperty PaletteProperty = Register(nameof(Palette), RfPalette.FromColors("Meter", Color.FromRgb(30, 170, 90), Color.FromRgb(60, 210, 90), Color.FromRgb(240, 210, 60), Color.FromRgb(245, 70, 50)), valid: v => v is not null);
    /// <summary>The colours of levels, or of frequencies.</summary>
    [Category("Look")] public RfPalette Palette { get => Get<RfPalette>(PaletteProperty); set => SetValue(PaletteProperty, value); }

    public static readonly DependencyProperty PlotMarginProperty = Register(nameof(PlotMargin), new Thickness(0, 6, 10, 2));
    [Category("Look")] public Thickness PlotMargin { get => Get<Thickness>(PlotMarginProperty); set => SetValue(PlotMarginProperty, value); }

    public static readonly DependencyProperty PlotBackgroundProperty = Register<Brush?>(nameof(PlotBackground), Solid(255, 8, 10, 18));
    [Category("Look")] public Brush? PlotBackground { get => Get<Brush?>(PlotBackgroundProperty); set => SetValue(PlotBackgroundProperty, value); }

    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush), Solid(255, 176, 182, 198));
    [Category("Look")] public Brush? TextBrush { get => Get<Brush?>(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    public static readonly DependencyProperty GridBrushProperty = Register<Brush?>(nameof(GridBrush), Solid(255, 40, 45, 58));
    [Category("Look")] public Brush? GridBrush { get => Get<Brush?>(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    public static readonly DependencyProperty MarkerBrushProperty = Register<Brush?>(nameof(MarkerBrush), Solid(255, 255, 215, 90));
    [Category("Look")] public Brush? MarkerBrush { get => Get<Brush?>(MarkerBrushProperty); set => SetValue(MarkerBrushProperty, value); }

    public static readonly DependencyProperty FilterBrushProperty = Register<Brush?>(nameof(FilterBrush), Solid(130, 60, 20, 24));
    /// <summary>Over what the filter cuts off.</summary>
    [Category("Look")] public Brush? FilterBrush { get => Get<Brush?>(FilterBrushProperty); set => SetValue(FilterBrushProperty, value); }

    public static readonly DependencyProperty CursorBrushProperty = Register<Brush?>(nameof(CursorBrush), Solid(170, 255, 255, 255));
    [Category("Look")] public Brush? CursorBrush { get => Get<Brush?>(CursorBrushProperty); set => SetValue(CursorBrushProperty, value); }

    public static readonly DependencyProperty ReadoutBackgroundProperty = Register<Brush?>(nameof(ReadoutBackground), Solid(220, 20, 23, 32));
    [Category("Look")] public Brush? ReadoutBackground { get => Get<Brush?>(ReadoutBackgroundProperty); set => SetValue(ReadoutBackgroundProperty, value); }
}
