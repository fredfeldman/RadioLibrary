using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RadioLibrary.Dsp;

namespace RadioLibrary.Demo;

/// <summary>A whole receiver: IQ samples to a spectrum and a waterfall, and the tuned signal to sound.</summary>
public partial class ReceiverPage : UserControl
{
    private const int FftSize = 4096;

    private readonly SimulatedBand _band = new();
    private readonly SimulatedBroadcast _broadcast = new(SimulatedBand.Rate);
    private readonly SignalAnalyzer _analyzer = new(SimulatedBand.Rate);
    private readonly Queue<float[]> _last = new();
    private SignalReport? _report;
    private volatile bool _isBroadcast;
    private readonly Receiver _receiver = new(SimulatedBand.Rate);
    private readonly IqSpectrum _spectrum = new(FftSize);
    private readonly float[] _levels = new float[FftSize];

    private double Center => _isBroadcast ? 98e6 : SimulatedBand.Center;

    public ReceiverPage()
    {
        InitializeComponent();
        Modes.ItemsSource = Enum.GetValues<DemodMode>();
        Spectrum.Span = SimulatedBand.Rate;

        foreach (var property in new[] { RfDisplay.TunedFrequencyProperty, RfDisplay.PassbandLowProperty, RfDisplay.PassbandHighProperty })
            DependencyPropertyDescriptor.FromProperty(property, typeof(RfDisplay)).AddValueChanged(Spectrum, (_, _) => Follow());
        // A click on a station takes its mode too.
        Spectrum.FrequencyClick += (_, e) =>
        {
            if (_isBroadcast) return;
            foreach (var (hz, mode) in SimulatedBand.Stations)
            {
                if (Math.Abs(e.Frequency - SimulatedBand.Center - hz) > 4000) continue;
                Listen(hz, mode);
                e.Handled = true;
            }
        };
        ShowBand();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => ShowStatus();
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();
    }

    public void Listen(double offset, DemodMode mode)
    {
        Spectrum.TunedFrequency = Center + offset;
        Modes.SelectedItem = mode;
    }

    /// <summary>Receives for a time. Call it from any one thread.</summary>
    public void Receive(double seconds)
    {
        const double step = 1 / 30.0;
        for (double t = 0; t < seconds - step / 2; t += step)
        {
            bool broadcast = _isBroadcast;
            double center = Center;
            var iq = broadcast ? _broadcast.Next(step) : _band.Next(step);
            lock (_last)
            {
                _last.Enqueue(iq);
                while (_last.Count > 1 / step) _last.Dequeue();
            }
            if (iq.Length >= 2 * FftSize)
            {
                _spectrum.Compute(iq, _levels);
                Spectrum.Push(_levels, center, SimulatedBand.Rate);
                foreach (var display in Followers) display.Push(_levels, center, SimulatedBand.Rate);
            }
            // The sound would go to the sound card here too.
            Sound.Push(_receiver.Process(iq), _receiver.AudioRate, _receiver.Channels);
        }
    }

    private RfDisplay[]? _followers;
    private RfDisplay[] Followers => _followers ??= Dispatcher.Invoke(() => ((Grid)Spectrum.Parent).Children.OfType<RfDisplay>().Where(d => d != Spectrum).ToArray());

    private void Follow()
    {
        if (!(Spectrum.PassbandHigh > Spectrum.PassbandLow)) return;
        _receiver.Settings = _receiver.Settings with
        {
            Offset = Spectrum.TunedFrequency - Center, FilterLow = Spectrum.PassbandLow, FilterHigh = Spectrum.PassbandHigh,
        };
        ShowStatus();
    }

    /// <param name="broadcast">A broadcast station in stereo, or many small ones.</param>
    public void ChooseBand(bool broadcast) => Band.SelectedIndex = broadcast ? 1 : 0;

    private void OnBand(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        _isBroadcast = Band.SelectedIndex == 1;
        lock (_last) _last.Clear();
        ShowBand();
    }

    private void ShowBand()
    {
        Spectrum.CenterFrequency = Center;
        Spectrum.Markers = _isBroadcast ? [] : [.. SimulatedBand.Stations.Select(s => new RfMarker(Center + s.Hz, s.Mode.ToString().ToUpperInvariant()))];
        Sound.MaximumFrequency = _isBroadcast ? 16000 : 4000;
        if (_isBroadcast) Listen(0, DemodMode.Wfm);
        else Listen(SimulatedBand.Stations[1].Hz, SimulatedBand.Stations[1].Mode);
    }

    private async void OnAnalyze(object sender, RoutedEventArgs e)
    {
        Analyze.IsEnabled = Use.IsEnabled = false;
        await Task.Run(FindOut);
        ShowReport();
        Analyze.IsEnabled = true;
    }

    /// <summary>Looks at the last second around the tuned frequency.</summary>
    internal void FindOut()
    {
        float[] iq;
        lock (_last) iq = [.. _last.SelectMany(block => block)];
        _report = iq.Length < SimulatedBand.Rate / 4 ? null : _analyzer.Analyze(iq, _receiver.Settings.Offset);
    }

    internal void ShowReport()
    {
        Use.IsEnabled = _report?.Settings is not null;
        Found.Text = _report is not { } r ? "Too little received so far."
            : r.Kind == SignalKind.Noise ? "There is no signal here."
            : $"{r.Kind}, {r.Confidence:0 %} sure.  {(Center + r.Offset) / 1e6:0.0000} MHz, {r.Bandwidth / 1000:0.0} kHz wide, {r.SignalToNoise:0} dB over the noise"
                + (r.SymbolRate is { } rate ? $", {rate:0} symbols/s" : "") + (r.Shift is { } shift ? $", shift {shift:0} Hz" : "")
                + (r.Demodulator is { } mode ? $".  Receive with {mode.ToString().ToUpperInvariant()}." : ".");
    }

    private void OnUse(object sender, RoutedEventArgs e)
    {
        if (_report?.Settings is { } settings) Take(settings);
    }

    private void OnMode(object sender, SelectionChangedEventArgs e) =>
        Take(ReceiverSettings.For((DemodMode)Modes.SelectedItem) with { Offset = Spectrum.TunedFrequency - Center });

    private bool _taking;

    private void Take(ReceiverSettings settings)
    {
        // The list changes along, and would come back here.
        if (_taking) return;
        _taking = true;
        settings = settings with { Squelch = _receiver.Settings.Squelch };
        Modes.SelectedItem = settings.Mode;
        _receiver.Settings = settings;
        Spectrum.TunedFrequency = Center + settings.Offset;
        Spectrum.PassbandLow = settings.FilterLow;
        Spectrum.PassbandHigh = settings.FilterHigh;
        // Between the two, the old and the new edge may have been crossed.
        _receiver.Settings = settings;
        _taking = false;
        Follow();
    }

    private void OnSquelch(object sender, RoutedEventArgs e) =>
        _receiver.Settings = _receiver.Settings with { Squelch = Squelch.IsChecked == true ? -50 : double.NaN };

    internal void ShowStatus()
    {
        Status.Text = $"{Spectrum.TunedFrequency / 1e6:0.0000} MHz   {_receiver.SignalLevel,6:0.0} dB   {(_receiver.SquelchOpen ? "open" : "silent")}{(_receiver.IsStereo ? "   stereo" : "")}";
        var rds = _receiver.Rds;
        Programme.Text = $"{rds.StationName}   {rds.RadioText}   {rds.ProgramTypeName()}   {rds.Clock:t}";
        Programme.Visibility = rds.ProgramId is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
