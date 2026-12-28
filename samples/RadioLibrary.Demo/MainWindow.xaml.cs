using System.Windows;
using System.Windows.Controls;

namespace RadioLibrary.Demo;

public partial class MainWindow : Window
{
    private const double FramesPerSecond = 30;

    private readonly RfFeed _feed = new();
    private readonly object _lock = new();
    private RfSpectrum _spectrum = new();
    private RfWaterfall _waterfall = new();
    private RfWaterfall3D _landscape = new();
    private readonly AudioFeed _audio = new();
    private readonly SimulatedAudio _sound = new();
    private Preset _preset = Preset.All[0];
    private double _center;

    public MainWindow()
    {
        InitializeComponent();
        Presets.ItemsSource = Preset.All;
        Presets.SelectedIndex = 0;
        AudioPresets.ItemsSource = AudioPreset.All;
        AudioPresets.SelectedIndex = 0;
    }

    /// <summary>Receives on a thread of its own, as a radio does.</summary>
    public void Start()
    {
        Receiver.AllowSound();
        var stop = new CancellationTokenSource();
        Closed += (_, _) => stop.Cancel();
        new Thread(() =>
        {
            // By the clock: the sound card wants a second of sound for every second.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (double due = 0; !stop.IsCancellationRequested; due += 1 / FramesPerSecond)
            {
                double early = due - clock.Elapsed.TotalSeconds;
                if (early > 0) Thread.Sleep(TimeSpan.FromSeconds(early));
                // After the computer was asleep there is nothing to make up for.
                else if (early < -1) due = clock.Elapsed.TotalSeconds;
                lock (_lock) _feed.Push(_preset.Radio.Next(_center, 1 / FramesPerSecond), _center, _preset.Radio.Span);
                Receiver.Receive(1 / FramesPerSecond);
                _audio.Push(_sound.Next(1 / FramesPerSecond), SimulatedAudio.Rate, 2);
            }
        }) { IsBackground = true, Name = "Simulated radio" }.Start();
    }

    /// <summary>Shows the noise as it is received.</summary>
    public void LeaveNoise() => _spectrum.FlattenNoise = _waterfall.FlattenNoise = _landscape.FlattenNoise = false;

    /// <summary>Looks back at a signal, and measures it.</summary>
    public void ShowAnalysis()
    {
        _waterfall.State = WaterfallState.Stopped;
        _waterfall.ScrollOffset = 60;
        _waterfall.TimeZoom = 2;
        _waterfall.ShowTimeTrace = _waterfall.ShowSpectrumTrace = true;
        var now = _waterfall.NewestTime!.Value;
        _waterfall.Measure(14.2155e6, 14.2205e6, now.AddSeconds(-15), now.AddSeconds(-5));
    }

    public void ShowMode(WaterfallMode mode) => _waterfall.Mode = _landscape.Mode = mode;

    /// <summary>Receives a number of spectra at once.</summary>
    public void Simulate(int spectra)
    {
        var time = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < spectra; i++)
            _feed.Push(_preset.Radio.Next(_center, 1 / FramesPerSecond), _center, _preset.Radio.Span, time.AddSeconds(i / FramesPerSecond));
    }

    public void Apply(Preset preset)
    {
        Displays.Children.Remove(_spectrum);
        Displays.Children.Remove(_waterfall);
        Displays.Children.Remove(_landscape);
        _spectrum.Feed = null;
        _waterfall.SyncWith = _landscape.SyncWith = null;

        // New ones, so that nothing of the last use is left.
        _spectrum = new RfSpectrum { CenterFrequency = preset.Center, Span = preset.Radio.Span, Feed = _feed };
        _waterfall = new RfWaterfall { SyncWith = _spectrum, FrequencyAxis = FrequencyAxisPlacement.None };
        preset.Set(_spectrum, _waterfall);
        _landscape = new RfWaterfall3D
        {
            SyncWith = _spectrum, FrequencyAxis = FrequencyAxisPlacement.None, Palette = _waterfall.Palette, LevelUnit = _waterfall.LevelUnit, AutoLevel = _waterfall.AutoLevel, FlattenNoise = _waterfall.FlattenNoise,
            ReferenceLevel = _waterfall.ReferenceLevel, LevelRange = _waterfall.LevelRange, BinAlignment = _waterfall.BinAlignment, LinesPerSecond = 12,
        };
        Grid.SetRow(_waterfall, 3);
        Grid.SetRow(_landscape, 3);
        Displays.Children.Add(_landscape);
        LandscapeTab.Content = new OptionsPanel(_landscape);
        OnIn3D(this, new());
        Displays.Children.Add(_spectrum);
        Displays.Children.Add(_waterfall);
        SpectrumTab.Content = new OptionsPanel(_spectrum);
        WaterfallTab.Content = new OptionsPanel(_waterfall);
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(RfDisplay.CenterFrequencyProperty, typeof(RfDisplay))
            .AddValueChanged(_spectrum, (s, _) => { lock (_lock) _center = ((RfDisplay)s!).CenterFrequency; });
        lock (_lock) (_preset, _center) = (preset, preset.Center);
    }

    internal void OnIn3D(object sender, RoutedEventArgs e)
    {
        bool on = In3D.IsChecked == true;
        _landscape.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        _waterfall.Visibility = on ? Visibility.Hidden : Visibility.Visible;
        Bar.Waterfall = on ? _landscape : _waterfall;
    }

    private void OnAudioPreset(object sender, SelectionChangedEventArgs e)
    {
        if (AudioDisplay.Content is AudioDisplay old) old.Feed = null;
        var display = ((AudioPreset)AudioPresets.SelectedItem).Make();
        display.Feed = _audio;
        AudioDisplay.Content = display;
        AudioOptions.Content = new OptionsPanel(display);
    }

    /// <summary>Hears some seconds at once.</summary>
    public void SimulateSound(double seconds) => _audio.Push(_sound.Next(seconds), SimulatedAudio.Rate, 2);

    private void OnPreset(object sender, SelectionChangedEventArgs e) => Apply((Preset)Presets.SelectedItem);
    private void OnResetView(object sender, RoutedEventArgs e) => _spectrum.ResetView();
    private void OnClearHold(object sender, RoutedEventArgs e) => _spectrum.ClearHold();
    private void OnClear(object sender, RoutedEventArgs e) { _spectrum.Clear(); _waterfall.Clear(); _landscape.Clear(); }
}
