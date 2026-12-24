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
    private readonly Receiver _receiver = new(SimulatedBand.Rate);
    private readonly IqSpectrum _spectrum = new(FftSize);
    private readonly float[] _levels = new float[FftSize];

    public ReceiverPage()
    {
        InitializeComponent();
        Modes.ItemsSource = Enum.GetValues<DemodMode>();
        Spectrum.CenterFrequency = SimulatedBand.Center;
        Spectrum.Span = SimulatedBand.Rate;
        Spectrum.Markers = [.. SimulatedBand.Stations.Select(s => new RfMarker(SimulatedBand.Center + s.Hz, s.Mode.ToString().ToUpperInvariant()))];

        foreach (var property in new[] { RfDisplay.TunedFrequencyProperty, RfDisplay.PassbandLowProperty, RfDisplay.PassbandHighProperty })
            DependencyPropertyDescriptor.FromProperty(property, typeof(RfDisplay)).AddValueChanged(Spectrum, (_, _) => Follow());
        // A click on a station takes its mode too.
        Spectrum.FrequencyClick += (_, e) =>
        {
            foreach (var (hz, mode) in SimulatedBand.Stations)
            {
                if (Math.Abs(e.Frequency - SimulatedBand.Center - hz) > 4000) continue;
                Listen(hz, mode);
                e.Handled = true;
            }
        };
        Listen(SimulatedBand.Stations[1].Hz, SimulatedBand.Stations[1].Mode);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => ShowStatus();
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();
    }

    public void Listen(double offset, DemodMode mode)
    {
        Spectrum.TunedFrequency = SimulatedBand.Center + offset;
        Modes.SelectedItem = mode;
    }

    /// <summary>Receives for a time. Call it from any one thread.</summary>
    public void Receive(double seconds)
    {
        const double step = 1 / 30.0;
        for (double t = 0; t < seconds - step / 2; t += step)
        {
            var iq = _band.Next(step);
            if (iq.Length >= 2 * FftSize)
            {
                _spectrum.Compute(iq, _levels);
                Spectrum.Push(_levels, SimulatedBand.Center, SimulatedBand.Rate);
                foreach (var display in Followers) display.Push(_levels, SimulatedBand.Center, SimulatedBand.Rate);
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
            Offset = Spectrum.TunedFrequency - SimulatedBand.Center, FilterLow = Spectrum.PassbandLow, FilterHigh = Spectrum.PassbandHigh,
        };
        ShowStatus();
    }

    private void OnMode(object sender, SelectionChangedEventArgs e)
    {
        var settings = ReceiverSettings.For((DemodMode)Modes.SelectedItem) with { Offset = _receiver.Settings.Offset, Squelch = _receiver.Settings.Squelch };
        _receiver.Settings = settings;
        Spectrum.PassbandLow = settings.FilterLow;
        Spectrum.PassbandHigh = settings.FilterHigh;
        // Between the two, the old and the new edge may have been crossed.
        _receiver.Settings = settings;
        Follow();
    }

    private void OnSquelch(object sender, RoutedEventArgs e) =>
        _receiver.Settings = _receiver.Settings with { Squelch = Squelch.IsChecked == true ? -50 : double.NaN };

    internal void ShowStatus() =>
        Status.Text = $"{Spectrum.TunedFrequency / 1e6:0.0000} MHz   {_receiver.SignalLevel,6:0.0} dB   {(_receiver.SquelchOpen ? "open" : "silent")}";
}
