using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace RadioLibrary;

public abstract partial class RfDisplay
{
    // The brushes come first: the properties below use them as defaults, and statics initialise in order.
    internal static Brush Solid(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>What a change of the property asks for.</summary>
    protected enum Redraw
    {
        No,
        /// <summary>Draw again from what there is.</summary>
        Overlay,
        /// <summary>The bins fall on other pixels or in other colours.</summary>
        Data,
    }

    protected static DependencyProperty Register<TOwner, T>(string name, T value, Redraw redraw = Redraw.Overlay,
        bool twoWay = false, Predicate<T>? valid = null, CoerceValueCallback? coerce = null, Action<TOwner>? changed = null)
        where TOwner : RfDisplay
    {
        var flags = redraw == Redraw.No ? FrameworkPropertyMetadataOptions.None : FrameworkPropertyMetadataOptions.AffectsRender;
        if (twoWay) flags |= FrameworkPropertyMetadataOptions.BindsTwoWayByDefault;
        PropertyChangedCallback callback = (d, _) =>
        {
            if (redraw == Redraw.Data) ((RfDisplay)d).OnViewChanged();
            changed?.Invoke((TOwner)d);
        };
        return DependencyProperty.Register(name, typeof(T), typeof(TOwner),
            new FrameworkPropertyMetadata(value, flags, callback, coerce),
            valid is null ? null : v => valid((T)v));
    }

    internal static bool Finite(double v) => double.IsFinite(v);
    internal static bool Positive(double v) => double.IsFinite(v) && v > 0;
    internal static bool NotNegative(double v) => double.IsFinite(v) && v >= 0;
    internal static bool FiniteOrNaN(double v) => !double.IsInfinity(v);

    protected T Get<T>(DependencyProperty property) => (T)GetValue(property);

    // ── Data ──

    public static readonly DependencyProperty FeedProperty = DependencyProperty.Register(nameof(Feed), typeof(RfFeed), typeof(RfDisplay),
        new PropertyMetadata(null, (d, e) =>
        {
            (e.OldValue as RfFeed)?.Displays.Detach((RfDisplay)d);
            (e.NewValue as RfFeed)?.Displays.Attach((RfDisplay)d);
        }));
    /// <summary>Where spectra come from, for a view model. Or call <see cref="Push(ReadOnlySpan{float})"/>.</summary>
    [Category("Data")] public RfFeed? Feed { get => Get<RfFeed?>(FeedProperty); set => SetValue(FeedProperty, value); }

    public static readonly DependencyProperty IsPausedProperty = Register<RfDisplay, bool>(nameof(IsPaused), false, Redraw.No);
    /// <summary>Drops what comes in, and keeps the picture.</summary>
    [Category("Data")] public bool IsPaused { get => Get<bool>(IsPausedProperty); set => SetValue(IsPausedProperty, value); }

    public static readonly DependencyProperty BinAlignmentProperty = Register<RfDisplay, BinAlignment>(nameof(BinAlignment), BinAlignment.Centered, Redraw.Data);
    [Category("Data")] public BinAlignment BinAlignment { get => Get<BinAlignment>(BinAlignmentProperty); set => SetValue(BinAlignmentProperty, value); }

    public static readonly DependencyProperty LevelOffsetProperty = Register<RfDisplay, double>(nameof(LevelOffset), 0, Redraw.No, valid: Finite);
    /// <summary>In dB, added to each spectrum as it comes in: the calibration, or the gain in front of the receiver.</summary>
    [Category("Data")] public double LevelOffset { get => Get<double>(LevelOffsetProperty); set => SetValue(LevelOffsetProperty, value); }

    public static readonly DependencyProperty DetectorProperty = Register<RfDisplay, Detector>(nameof(Detector), Detector.Peak, Redraw.Data);
    /// <summary>What a pixel shows of the bins inside it.</summary>
    [Category("Data")] public Detector Detector { get => Get<Detector>(DetectorProperty); set => SetValue(DetectorProperty, value); }

    public static readonly DependencyProperty InterpolateProperty = Register<RfDisplay, bool>(nameof(Interpolate), true, Redraw.Data);
    /// <summary>Slopes between bins wider than a pixel. False shows them as steps.</summary>
    [Category("Data")] public bool Interpolate { get => Get<bool>(InterpolateProperty); set => SetValue(InterpolateProperty, value); }

    // ── Frequency ──

    private static object CoerceZoom(DependencyObject d, object value) => Math.Clamp((double)value, 1, ((RfDisplay)d).MaxZoom);

    private static object CoercePan(DependencyObject d, object value) => ((RfDisplay)d).ClampPan((double)value);

    private static void Recoerce(RfDisplay d)
    {
        d.CoerceValue(ZoomProperty);
        d.CoerceValue(PanOffsetProperty);
    }

    public static readonly DependencyProperty CenterFrequencyProperty = Register<RfDisplay, double>(nameof(CenterFrequency), 100e6, Redraw.Data, true, Finite);
    /// <summary>In Hz, the middle of the received span.</summary>
    [Category("Frequency")] public double CenterFrequency { get => Get<double>(CenterFrequencyProperty); set => SetValue(CenterFrequencyProperty, value); }

    public static readonly DependencyProperty SpanProperty = Register<RfDisplay, double>(nameof(Span), 2e6, Redraw.Data, valid: Positive, changed: Recoerce);
    /// <summary>In Hz, all that is received: the sample rate, or the width of a sweep.</summary>
    [Category("Frequency")] public double Span { get => Get<double>(SpanProperty); set => SetValue(SpanProperty, value); }

    public static readonly DependencyProperty MaxZoomProperty = Register<RfDisplay, double>(nameof(MaxZoom), 256, Redraw.No, valid: v => Finite(v) && v >= 1, changed: Recoerce);
    [Category("Frequency")] public double MaxZoom { get => Get<double>(MaxZoomProperty); set => SetValue(MaxZoomProperty, value); }

    public static readonly DependencyProperty ZoomProperty = Register<RfDisplay, double>(nameof(Zoom), 1, Redraw.Data, true, Finite, CoerceZoom, Recoerce);
    /// <summary>1 shows the whole span, 2 half of it.</summary>
    [Category("Frequency")] public double Zoom { get => Get<double>(ZoomProperty); set => SetValue(ZoomProperty, value); }

    public static readonly DependencyProperty PanOffsetProperty = Register<RfDisplay, double>(nameof(PanOffset), 0, Redraw.Data, true, Finite, CoercePan);
    /// <summary>In Hz, from the centre of the span to the centre of the view. Kept inside the span.</summary>
    [Category("Frequency")] public double PanOffset { get => Get<double>(PanOffsetProperty); set => SetValue(PanOffsetProperty, value); }

    public static readonly DependencyProperty FrequencyOffsetProperty = Register<RfDisplay, double>(nameof(FrequencyOffset), 0, valid: Finite);
    /// <summary>In Hz, added to the frequencies in labels only: the oscillator of an LNB, transverter or upconverter.</summary>
    [Category("Frequency")] public double FrequencyOffset { get => Get<double>(FrequencyOffsetProperty); set => SetValue(FrequencyOffsetProperty, value); }

    // ── Frequency axis ──

    public static readonly DependencyProperty FrequencyAxisProperty = Register<RfDisplay, FrequencyAxisPlacement>(nameof(FrequencyAxis), FrequencyAxisPlacement.Bottom, Redraw.Data);
    [Category("Axes")] public FrequencyAxisPlacement FrequencyAxis { get => Get<FrequencyAxisPlacement>(FrequencyAxisProperty); set => SetValue(FrequencyAxisProperty, value); }

    public static readonly DependencyProperty FrequencyAxisModeProperty = Register<RfDisplay, FrequencyAxisMode>(nameof(FrequencyAxisMode), FrequencyAxisMode.Absolute);
    [Category("Axes")] public FrequencyAxisMode FrequencyAxisMode { get => Get<FrequencyAxisMode>(FrequencyAxisModeProperty); set => SetValue(FrequencyAxisModeProperty, value); }

    public static readonly DependencyProperty FrequencyUnitProperty = Register<RfDisplay, FrequencyUnit>(nameof(FrequencyUnit), FrequencyUnit.Auto);
    [Category("Axes")] public FrequencyUnit FrequencyUnit { get => Get<FrequencyUnit>(FrequencyUnitProperty); set => SetValue(FrequencyUnitProperty, value); }

    public static readonly DependencyProperty FrequencyStepProperty = Register<RfDisplay, double>(nameof(FrequencyStep), 0, valid: NotNegative);
    /// <summary>In Hz between labels. 0 fits them to the width, as does a step too small to draw.</summary>
    [Category("Axes")] public double FrequencyStep { get => Get<double>(FrequencyStepProperty); set => SetValue(FrequencyStepProperty, value); }

    public static readonly DependencyProperty FrequencyLabelSpacingProperty = Register<RfDisplay, double>(nameof(FrequencyLabelSpacing), 90, valid: v => Finite(v) && v >= 10);
    /// <summary>The least room for a label that fits itself.</summary>
    [Category("Axes")] public double FrequencyLabelSpacing { get => Get<double>(FrequencyLabelSpacingProperty); set => SetValue(FrequencyLabelSpacingProperty, value); }

    public static readonly DependencyProperty AxisWidthProperty = Register<RfDisplay, double>(nameof(AxisWidth), 56, Redraw.Data, valid: NotNegative);
    /// <summary>Room at the left for levels or times. 0 hides them. Give stacked displays the same.</summary>
    [Category("Axes")] public double AxisWidth { get => Get<double>(AxisWidthProperty); set => SetValue(AxisWidthProperty, value); }

    public static readonly DependencyProperty ShowGridProperty = Register<RfDisplay, bool>(nameof(ShowGrid), true);
    [Category("Axes")] public bool ShowGrid { get => Get<bool>(ShowGridProperty); set => SetValue(ShowGridProperty, value); }

    // ── Level ──

    public static readonly DependencyProperty ReferenceLevelProperty = Register<RfDisplay, double>(nameof(ReferenceLevel), 0, Redraw.Data, true, Finite);
    /// <summary>In dB, the top of the scale: the strongest colour of a waterfall.</summary>
    [Category("Level")] public double ReferenceLevel { get => Get<double>(ReferenceLevelProperty); set => SetValue(ReferenceLevelProperty, value); }

    public static readonly DependencyProperty LevelRangeProperty = Register<RfDisplay, double>(nameof(LevelRange), 120, Redraw.Data, true, Positive);
    /// <summary>In dB, from the top of the scale to the bottom.</summary>
    [Category("Level")] public double LevelRange { get => Get<double>(LevelRangeProperty); set => SetValue(LevelRangeProperty, value); }

    public static readonly DependencyProperty LevelUnitProperty = Register<RfDisplay, string>(nameof(LevelUnit), "dBFS");
    /// <summary>A label only: "dBm", "dBµV". Nothing is converted.</summary>
    [Category("Level")] public string LevelUnit { get => Get<string>(LevelUnitProperty); set => SetValue(LevelUnitProperty, value); }

    public static readonly DependencyProperty AutoLevelProperty = Register<RfDisplay, bool>(nameof(AutoLevel), false, Redraw.No);
    /// <summary>Moves <see cref="ReferenceLevel"/> with the noise, and leaves <see cref="LevelRange"/>.</summary>
    [Category("Level")] public bool AutoLevel { get => Get<bool>(AutoLevelProperty); set => SetValue(AutoLevelProperty, value); }

    public static readonly DependencyProperty AutoLevelMarginProperty = Register<RfDisplay, double>(nameof(AutoLevelMargin), 10, Redraw.No, valid: Finite);
    /// <summary>In dB, from the bottom of the scale to the noise, with <see cref="AutoLevel"/>. Below 0 hides the noise of a waterfall.</summary>
    [Category("Level")] public double AutoLevelMargin { get => Get<double>(AutoLevelMarginProperty); set => SetValue(AutoLevelMarginProperty, value); }

    private static readonly DependencyPropertyKey NoiseFloorKey = DependencyProperty.RegisterReadOnly(nameof(NoiseFloor), typeof(double), typeof(RfDisplay), new PropertyMetadata(double.NaN));
    public static readonly DependencyProperty NoiseFloorProperty = NoiseFloorKey.DependencyProperty;
    /// <summary>In dB per bin, estimated and smoothed: a quarter of the bins lie below it, so that a crowded band does not lift it. NaN before the first spectrum.</summary>
    public double NoiseFloor => Get<double>(NoiseFloorProperty);

    // ── Tuning ──

    public static readonly DependencyProperty TunedFrequencyProperty = Register<RfDisplay, double>(nameof(TunedFrequency), double.NaN, twoWay: true, valid: FiniteOrNaN);
    /// <summary>In Hz, what the receiver listens to. NaN draws none.</summary>
    [Category("Tuning")] public double TunedFrequency { get => Get<double>(TunedFrequencyProperty); set => SetValue(TunedFrequencyProperty, value); }

    public static readonly DependencyProperty PassbandLowProperty = Register<RfDisplay, double>(nameof(PassbandLow), 0, twoWay: true, valid: Finite);
    /// <summary>In Hz from <see cref="TunedFrequency"/>: -3000 for LSB, -100000 for broadcast FM.</summary>
    [Category("Tuning")] public double PassbandLow { get => Get<double>(PassbandLowProperty); set => SetValue(PassbandLowProperty, value); }

    public static readonly DependencyProperty PassbandHighProperty = Register<RfDisplay, double>(nameof(PassbandHigh), 0, twoWay: true, valid: Finite);
    /// <summary>In Hz from <see cref="TunedFrequency"/>.</summary>
    [Category("Tuning")] public double PassbandHigh { get => Get<double>(PassbandHighProperty); set => SetValue(PassbandHighProperty, value); }

    public static readonly DependencyProperty TuningStepProperty = Register<RfDisplay, double>(nameof(TuningStep), 0, Redraw.No, valid: NotNegative);
    /// <summary>In Hz, of tuning by mouse, wheel and arrow keys. 0 is one pixel.</summary>
    [Category("Tuning")] public double TuningStep { get => Get<double>(TuningStepProperty); set => SetValue(TuningStepProperty, value); }

    // ── Input ──

    public static readonly DependencyProperty ClickToTuneProperty = Register<RfDisplay, bool>(nameof(ClickToTune), true, Redraw.No);
    [Category("Input")] public bool ClickToTune { get => Get<bool>(ClickToTuneProperty); set => SetValue(ClickToTuneProperty, value); }

    public static readonly DependencyProperty DragActionProperty = Register<RfDisplay, DragAction>(nameof(DragAction), DragAction.Pan, Redraw.No);
    [Category("Input")] public DragAction DragAction { get => Get<DragAction>(DragActionProperty); set => SetValue(DragActionProperty, value); }

    public static readonly DependencyProperty WheelActionProperty = Register<RfDisplay, WheelAction>(nameof(WheelAction), WheelAction.Zoom, Redraw.No);
    [Category("Input")] public WheelAction WheelAction { get => Get<WheelAction>(WheelActionProperty); set => SetValue(WheelActionProperty, value); }

    public static readonly DependencyProperty AllowPassbandDragProperty = Register<RfDisplay, bool>(nameof(AllowPassbandDrag), true, Redraw.No);
    /// <summary>Lets the user drag the edges of the passband.</summary>
    [Category("Input")] public bool AllowPassbandDrag { get => Get<bool>(AllowPassbandDragProperty); set => SetValue(AllowPassbandDragProperty, value); }

    public static readonly DependencyProperty AllowAxisDragProperty = Register<RfDisplay, bool>(nameof(AllowAxisDrag), true, Redraw.No);
    /// <summary>Lets the user drag and wheel the left axis: the levels of a spectrum, the past of a waterfall.</summary>
    [Category("Input")] public bool AllowAxisDrag { get => Get<bool>(AllowAxisDragProperty); set => SetValue(AllowAxisDragProperty, value); }

    // ── Cursor ──

    public static readonly DependencyProperty ShowCursorProperty = Register<RfDisplay, bool>(nameof(ShowCursor), true);
    /// <summary>A line and a readout under the mouse.</summary>
    [Category("Cursor")] public bool ShowCursor { get => Get<bool>(ShowCursorProperty); set => SetValue(ShowCursorProperty, value); }

    public static readonly DependencyProperty CursorFrequencyProperty = Register<RfDisplay, double>(nameof(CursorFrequency), double.NaN, twoWay: true, valid: FiniteOrNaN);
    /// <summary>In Hz, under the mouse. NaN when the mouse is elsewhere. Linked displays share it.</summary>
    public double CursorFrequency { get => Get<double>(CursorFrequencyProperty); set => SetValue(CursorFrequencyProperty, value); }

    // ── Marks ──

    private static void OnMarksChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var display = (RfDisplay)d;
        // Weak, because a view model's collection may outlive the display.
        if (e.OldValue is INotifyCollectionChanged old) CollectionChangedEventManager.RemoveHandler(old, display.OnMarksEdited);
        if (e.NewValue is INotifyCollectionChanged now) CollectionChangedEventManager.AddHandler(now, display.OnMarksEdited);
    }

    private void OnMarksEdited(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    public static readonly DependencyProperty MarkersProperty = DependencyProperty.Register(nameof(Markers), typeof(IEnumerable<RfMarker>), typeof(RfDisplay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnMarksChanged));
    /// <summary>Named frequencies. An observable collection updates the display.</summary>
    [Category("Marks")] public IEnumerable<RfMarker>? Markers { get => Get<IEnumerable<RfMarker>?>(MarkersProperty); set => SetValue(MarkersProperty, value); }

    public static readonly DependencyProperty BandsProperty = DependencyProperty.Register(nameof(Bands), typeof(IEnumerable<RfBand>), typeof(RfDisplay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnMarksChanged));
    /// <summary>Named ranges. An observable collection updates the display.</summary>
    [Category("Marks")] public IEnumerable<RfBand>? Bands { get => Get<IEnumerable<RfBand>?>(BandsProperty); set => SetValue(BandsProperty, value); }

    public static readonly DependencyProperty ShowMarksProperty = Register<RfDisplay, bool>(nameof(ShowMarks), true);
    /// <summary>Draws <see cref="Markers"/> and <see cref="Bands"/>.</summary>
    [Category("Marks")] public bool ShowMarks { get => Get<bool>(ShowMarksProperty); set => SetValue(ShowMarksProperty, value); }

    public static readonly DependencyProperty ShowMarkLabelsProperty = Register<RfDisplay, bool>(nameof(ShowMarkLabels), true);
    [Category("Marks")] public bool ShowMarkLabels { get => Get<bool>(ShowMarkLabelsProperty); set => SetValue(ShowMarkLabelsProperty, value); }

    public static readonly DependencyProperty ShowCenterLineProperty = Register<RfDisplay, bool>(nameof(ShowCenterLine), false);
    [Category("Marks")] public bool ShowCenterLine { get => Get<bool>(ShowCenterLineProperty); set => SetValue(ShowCenterLineProperty, value); }

    // ── Look ──

    public static readonly DependencyProperty PaletteProperty = Register<RfDisplay, RfPalette>(nameof(Palette), RfPalette.Classic, Redraw.Data, valid: v => v is not null);
    /// <summary>The colours of levels.</summary>
    [Category("Look")] public RfPalette Palette { get => Get<RfPalette>(PaletteProperty); set => SetValue(PaletteProperty, value); }

    public static readonly DependencyProperty PlotMarginProperty = Register<RfDisplay, Thickness>(nameof(PlotMargin), new Thickness(0, 6, 10, 2), Redraw.Data);
    /// <summary>Room around the plot and its axes.</summary>
    [Category("Look")] public Thickness PlotMargin { get => Get<Thickness>(PlotMarginProperty); set => SetValue(PlotMarginProperty, value); }

    public static readonly DependencyProperty TextBrushProperty = Register<RfDisplay, Brush?>(nameof(TextBrush), Solid(255, 176, 182, 198));
    /// <summary>Of all labels. Not <see cref="System.Windows.Controls.Control.Foreground"/>, which a window passes on: black, over a dark plot.</summary>
    [Category("Look")] public Brush? TextBrush { get => Get<Brush?>(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    public static readonly DependencyProperty PlotBackgroundProperty = Register<RfDisplay, Brush?>(nameof(PlotBackground), Solid(255, 8, 10, 18));
    [Category("Look")] public Brush? PlotBackground { get => Get<Brush?>(PlotBackgroundProperty); set => SetValue(PlotBackgroundProperty, value); }

    public static readonly DependencyProperty GridBrushProperty = Register<RfDisplay, Brush?>(nameof(GridBrush), Solid(255, 40, 45, 58));
    [Category("Look")] public Brush? GridBrush { get => Get<Brush?>(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    public static readonly DependencyProperty TuningBrushProperty = Register<RfDisplay, Brush?>(nameof(TuningBrush), Solid(255, 255, 110, 40));
    [Category("Look")] public Brush? TuningBrush { get => Get<Brush?>(TuningBrushProperty); set => SetValue(TuningBrushProperty, value); }

    public static readonly DependencyProperty PassbandBrushProperty = Register<RfDisplay, Brush?>(nameof(PassbandBrush), Solid(56, 255, 150, 60));
    [Category("Look")] public Brush? PassbandBrush { get => Get<Brush?>(PassbandBrushProperty); set => SetValue(PassbandBrushProperty, value); }

    public static readonly DependencyProperty MarkerBrushProperty = Register<RfDisplay, Brush?>(nameof(MarkerBrush), Solid(255, 255, 215, 90));
    [Category("Look")] public Brush? MarkerBrush { get => Get<Brush?>(MarkerBrushProperty); set => SetValue(MarkerBrushProperty, value); }

    public static readonly DependencyProperty BandBrushProperty = Register<RfDisplay, Brush?>(nameof(BandBrush), Solid(40, 80, 160, 255));
    [Category("Look")] public Brush? BandBrush { get => Get<Brush?>(BandBrushProperty); set => SetValue(BandBrushProperty, value); }

    public static readonly DependencyProperty CursorBrushProperty = Register<RfDisplay, Brush?>(nameof(CursorBrush), Solid(170, 255, 255, 255));
    [Category("Look")] public Brush? CursorBrush { get => Get<Brush?>(CursorBrushProperty); set => SetValue(CursorBrushProperty, value); }

    public static readonly DependencyProperty ReadoutBackgroundProperty = Register<RfDisplay, Brush?>(nameof(ReadoutBackground), Solid(220, 20, 23, 32));
    /// <summary>Behind the text over the plot.</summary>
    [Category("Look")] public Brush? ReadoutBackground { get => Get<Brush?>(ReadoutBackgroundProperty); set => SetValue(ReadoutBackgroundProperty, value); }

    // ── Linking ──

    private static readonly DependencyProperty[] Shared =
    [
        FeedProperty, CenterFrequencyProperty, SpanProperty, MaxZoomProperty, ZoomProperty, PanOffsetProperty, FrequencyOffsetProperty,
        FrequencyUnitProperty, FrequencyAxisModeProperty, AxisWidthProperty, PlotMarginProperty,
        TunedFrequencyProperty, PassbandLowProperty, PassbandHighProperty, TuningStepProperty, CursorFrequencyProperty,
        MarkersProperty, BandsProperty,
    ];

    private readonly List<DependencyProperty> _linked = [];

    public static readonly DependencyProperty SyncWithProperty = DependencyProperty.Register(nameof(SyncWith), typeof(RfDisplay), typeof(RfDisplay),
        new PropertyMetadata(null, (d, e) => ((RfDisplay)d).Link(e.NewValue as RfDisplay)));
    /// <summary>
    /// Another display to share feed, frequency view, tuning, cursor, marks and margins with, so that a spectrum
    /// and a waterfall move as one. It binds those properties to the other display's, except the ones you set here.
    /// Levels and colours stay apart.
    /// </summary>
    [Category("Data")] public RfDisplay? SyncWith { get => Get<RfDisplay?>(SyncWithProperty); set => SetValue(SyncWithProperty, value); }

    private void Link(RfDisplay? other)
    {
        foreach (var property in _linked)
            if (BindingOperations.GetBinding(this, property)?.Source is RfDisplay) ClearValue(property);
        _linked.Clear();
        if (other is null) return;
        if (other == this) throw new ArgumentException("A display cannot be linked with itself.");
        foreach (var property in Shared)
        {
            if (ReadLocalValue(property) != DependencyProperty.UnsetValue) continue;
            bool twoWay = property.GetMetadata(typeof(RfDisplay)) is FrameworkPropertyMetadata { BindsTwoWayByDefault: true };
            BindingOperations.SetBinding(this, property, new Binding
            {
                Source = other,
                Path = new PropertyPath(property),
                Mode = twoWay ? BindingMode.TwoWay : BindingMode.OneWay,
            });
            _linked.Add(property);
        }
    }
}
