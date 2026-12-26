using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>Buttons for a waterfall: live, pause, stop and review, its place in the past, time zoom, and the tools to analyze signals.</summary>
public partial class WaterfallBar : UserControl
{
    private static readonly double[] Speeds = [0.1, 0.25, 0.5, 1, 2, 4, 10];
    private static readonly (string Name, WaterfallMode Mode)[] Modes =
        [("Level", WaterfallMode.Level), ("Above noise", WaterfallMode.AboveNoise), ("Changes", WaterfallMode.Changes), ("Difference", WaterfallMode.Difference)];

    public static readonly DependencyProperty WaterfallProperty = DependencyProperty.Register(nameof(Waterfall), typeof(RfHistoryDisplay), typeof(WaterfallBar),
        new PropertyMetadata(null, (d, e) => ((WaterfallBar)d).Follow()));
    /// <summary>An <see cref="RfWaterfall"/> or <see cref="RfWaterfall3D"/>. The bar shows and changes its options, and has none of its own.</summary>
    [Category("Data")] public RfHistoryDisplay? Waterfall { get => (RfHistoryDisplay?)GetValue(WaterfallProperty); set => SetValue(WaterfallProperty, value); }

    private static DependencyProperty Brush(string name, Brush value) => DependencyProperty.Register(name, typeof(Brush), typeof(WaterfallBar), new PropertyMetadata(value));

    public static readonly DependencyProperty ButtonBrushProperty = Brush(nameof(ButtonBrush), RfDisplay.Solid(255, 31, 36, 48));
    [Category("Look")] public Brush ButtonBrush { get => (Brush)GetValue(ButtonBrushProperty); set => SetValue(ButtonBrushProperty, value); }

    public static readonly DependencyProperty AccentBrushProperty = Brush(nameof(AccentBrush), RfDisplay.Solid(255, 255, 168, 64));
    /// <summary>Of a button that is on.</summary>
    [Category("Look")] public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }

    public static readonly DependencyProperty CheckedTextBrushProperty = Brush(nameof(CheckedTextBrush), RfDisplay.Solid(255, 20, 16, 8));
    [Category("Look")] public Brush CheckedTextBrush { get => (Brush)GetValue(CheckedTextBrushProperty); set => SetValue(CheckedTextBrushProperty, value); }

    private RfHistoryDisplay? _followed;
    private bool _showing;

    public WaterfallBar()
    {
        InitializeComponent();
        SpeedList.ItemsSource = Speeds.Select(s => "×" + s.ToString(CultureInfo.InvariantCulture)).ToList();
        ModeList.ItemsSource = Modes.Select(m => m.Name).ToList();
        // The waterfall must not keep a bar alive that is gone.
        Loaded += (_, _) => Follow();
        Unloaded += (_, _) => Leave();
        ShowAll();
    }

    private void Follow()
    {
        Leave();
        if (Waterfall is { } waterfall)
        {
            _followed = waterfall;
            waterfall.HistoryChanged += ShowAll;
            if (waterfall is RfWaterfall flat) flat.MeasurementChanged += OnMeasurement;
        }
        ShowAll();
    }

    private void Leave()
    {
        if (_followed is null) return;
        _followed.HistoryChanged -= ShowAll;
        if (_followed is RfWaterfall flat) flat.MeasurementChanged -= OnMeasurement;
        _followed = null;
    }

    private void OnMeasurement(object? sender, EventArgs e) => ShowAll();

    private void ShowAll()
    {
        _showing = true;
        IsEnabled = Waterfall is not null;
        if (Waterfall is { } w)
        {
            LiveButton.IsChecked = w.State == WaterfallState.Live;
            PauseButton.IsChecked = w.State == WaterfallState.Paused;
            StopButton.IsChecked = w.State == WaterfallState.Stopped;
            ReviewButton.IsChecked = w.State == WaterfallState.Review;
            SpeedList.SelectedIndex = Array.IndexOf(Speeds, w.ReviewSpeed);
            LoopButton.IsChecked = w.ReviewLoop;
            Place.Maximum = Math.Max(0, w.LineCount - 1);
            Place.Value = Place.Maximum - w.ScrollOffset;
            PlaceText.Text = w.ScrollOffset > 0 && w.ViewTime is { } time && w.NewestTime is { } now
                ? "-" + (now - time).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s" : "";
            ZoomText.Text = "×" + w.TimeZoom.ToString("0.##", CultureInfo.InvariantCulture);
            ModeList.SelectedIndex = Array.FindIndex(Modes, m => m.Mode == w.Mode);
            ReferenceButton.Visibility = w.Mode == WaterfallMode.Difference ? Visibility.Visible : Visibility.Collapsed;
            var flat = w as RfWaterfall;
            MeasurePart.Visibility = flat is null ? Visibility.Collapsed : Visibility.Visible;
            MeasureButton.IsChecked = flat?.MeasureOnDrag;
            ZoomBoxButton.IsEnabled = flat?.Measurement is not null;
            TimeTraceButton.IsChecked = flat?.ShowTimeTrace;
            SpectrumTraceButton.IsChecked = flat?.ShowSpectrumTrace;
        }
        _showing = false;
    }

    // SetCurrentValue leaves the bindings of the waterfall alone.
    private void Change(DependencyProperty property, object value)
    {
        if (_showing) return;
        Waterfall?.SetCurrentValue(property, value);
        ShowAll();
    }

    private void OnState(object sender, RoutedEventArgs e) => Change(RfHistoryDisplay.StateProperty,
        sender == PauseButton ? WaterfallState.Paused : sender == StopButton ? WaterfallState.Stopped : sender == ReviewButton ? WaterfallState.Review : WaterfallState.Live);

    private void OnSpeed(object sender, SelectionChangedEventArgs e)
    {
        if (SpeedList.SelectedIndex >= 0) Change(RfHistoryDisplay.ReviewSpeedProperty, Speeds[SpeedList.SelectedIndex]);
    }

    private void OnLoop(object sender, RoutedEventArgs e) => Change(RfHistoryDisplay.ReviewLoopProperty, LoopButton.IsChecked == true);
    private void OnBack(object sender, RoutedEventArgs e) => Waterfall?.Step(-1);
    private void OnForward(object sender, RoutedEventArgs e) => Waterfall?.Step(1);
    private void OnPlace(object sender, RoutedPropertyChangedEventArgs<double> e) => Change(RfHistoryDisplay.ScrollOffsetProperty, (int)Math.Round(Place.Maximum - Place.Value));
    private void OnTimeOut(object sender, RoutedEventArgs e) => Waterfall?.ZoomTime(0.5);
    private void OnTimeIn(object sender, RoutedEventArgs e) => Waterfall?.ZoomTime(2);

    private void OnMode(object sender, SelectionChangedEventArgs e)
    {
        if (ModeList.SelectedIndex >= 0) Change(RfHistoryDisplay.ModeProperty, Modes[ModeList.SelectedIndex].Mode);
    }

    private void OnReference(object sender, RoutedEventArgs e) => Waterfall?.TakeReference();
    private void OnMeasure(object sender, RoutedEventArgs e) => Change(RfWaterfall.MeasureOnDragProperty, MeasureButton.IsChecked == true);
    private void OnZoomBox(object sender, RoutedEventArgs e) => (Waterfall as RfWaterfall)?.ZoomToMeasurement();

    private void OnTrace(object sender, RoutedEventArgs e) =>
        Change(sender == TimeTraceButton ? RfWaterfall.ShowTimeTraceProperty : RfWaterfall.ShowSpectrumTraceProperty, ((System.Windows.Controls.Primitives.ToggleButton)sender).IsChecked == true);
}
