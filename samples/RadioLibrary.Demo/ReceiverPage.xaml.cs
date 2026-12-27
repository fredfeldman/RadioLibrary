using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RadioLibrary.Audio;
using RadioLibrary.Dsp;

namespace RadioLibrary.Demo;

/// <summary>A whole receiver: IQ samples to a spectrum and a waterfall, and the tuned signal to sound.</summary>
public partial class ReceiverPage : UserControl
{
    private const int FftSize = 4096;

    private readonly SimulatedBand _band = new();
    private readonly SimulatedBroadcast _broadcast = new(SimulatedBand.Rate);
    private SignalAnalyzer _analyzer = new(SimulatedBand.Rate);
    private readonly Queue<float[]> _last = new();
    private SignalReport? _report;
    private readonly Lazy<SimulatedText> _text = new();
    private volatile Choice _simulated = TwoWay;
    private volatile Receiver _receiver = new(SimulatedBand.Rate);
    private volatile int _rate = SimulatedBand.Rate;
    private double _center = SimulatedBand.Center;
    private readonly IqSpectrum _spectrum = new(FftSize);
    private readonly float[] _levels = new float[FftSize];

    private readonly SoundOutput _output = new();
    /// <summary>What each VFO was left with.</summary>
    private readonly Dictionary<Vfo, ReceiverSettings> _vfos = [];
    private Vfo _vfo;

    private double Center => Volatile.Read(ref _center);

    public ReceiverPage()
    {
        InitializeComponent();
        Devices.ItemsSource = new[] { WindowsDefault };
        Devices.SelectedIndex = 0;
        SetVolume();
        _listing = true;
        Ears.ItemsSource = new[] { FromReceiver, FromFile };
        Ears.SelectedIndex = 0;
        _listing = false;
        Dial.ActiveVfoChanged += (_, _) => OnVfo();
        // Asked for here, so that the thread of the samples need not wait for this one.
        _ = Followers;
        ShowSources([]);
        StartText();

        foreach (var property in new[] { RfDisplay.TunedFrequencyProperty, RfDisplay.PassbandLowProperty, RfDisplay.PassbandHighProperty })
            DependencyPropertyDescriptor.FromProperty(property, typeof(RfDisplay)).AddValueChanged(Spectrum, (_, _) => Follow());
        // A click on a station takes its mode too.
        Spectrum.FrequencyClick += (_, e) =>
        {
            if (TakeSpot(e.Frequency)) { e.Handled = true; return; }
            if (_source is not null) return;
            if (_simulated == Texts && SimulatedText.Stations.MinBy(s => Math.Abs(e.Frequency - Center - s.Hz)) is var near && Math.Abs(e.Frequency - Center - near!.Hz) < 3000)
            {
                Listen(near.Hz, near.Mode);
                Decode(near.Decoder);
                e.Handled = true;
            }
            if (_simulated != TwoWay) return;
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
        Unloaded += (_, _) => { timer.Stop(); _output.Stop(); };
        _output.StateChanged += (_, _) => Dispatcher.BeginInvoke(ShowStatus);
        Dispatcher.ShutdownStarted += (_, _) =>
        {
            StopRecording();
            StopSoundRecording();
            CloseEars();
            _source?.Dispose();
            _output.Dispose();
        };
    }

    /// <summary>Plays while this page is open.</summary>
    public void AllowSound()
    {
        Loaded += (_, _) => OnSoundOn(this, new());
        if (IsLoaded) OnSoundOn(this, new());
    }

    private static readonly SoundDevice WindowsDefault = new("", "Default of Windows", true);

    private void OnSoundOn(object sender, RoutedEventArgs e)
    {
        if (SoundOn.IsChecked == true) _output.Start(); else _output.Stop();
    }

    private void OnVolume(object sender, RoutedPropertyChangedEventArgs<double> e) => SetVolume();

    // The square sounds more even over the length of the slider.
    private void SetVolume()
    {
        if (IsInitialized) _output.Volume = Volume.Value * Volume.Value;
    }

    private void OnDevices(object? sender, EventArgs e)
    {
        string? id = _output.DeviceId;
        Devices.ItemsSource = new[] { WindowsDefault }.Concat(SoundOutput.Devices()).ToArray();
        Devices.SelectedItem = Devices.Items.OfType<SoundDevice>().FirstOrDefault(d => d.Id == (id ?? ""));
    }

    private void OnDevice(object sender, SelectionChangedEventArgs e)
    {
        if (Devices.SelectedItem is SoundDevice device) _output.DeviceId = device.Id;
    }

    /// <summary>The dial has the frequencies of both; the mode and the filter are kept here.</summary>
    private void OnVfo()
    {
        _vfos[_vfo] = _receiver.Settings;
        _vfo = Dial.ActiveVfo;
        double tuned = Spectrum.TunedFrequency;
        Take(_vfos.TryGetValue(_vfo, out var settings) ? settings with { Offset = tuned - Center } : _receiver.Settings);
    }

    public void Listen(double offset, DemodMode mode)
    {
        Spectrum.TunedFrequency = Center + offset;
        Take(ReceiverSettings.For(mode) with { Offset = offset });
    }

    /// <summary>Receives for a time. Call it from any one thread.</summary>
    public void Receive(double seconds)
    {
        const double step = 1 / 30.0;
        for (double t = 0; t < seconds - step / 2; t += step)
        {
            // A real one sends by itself.
            if (_source is not null || _choosing) return;
            var band = _simulated;
            Process(band == Broadcast ? _broadcast.Next(step) : band == Texts ? _text.Value.Next(step) : _band.Next(step), CenterOf(band), SimulatedBand.Rate);
        }
    }

    private static double CenterOf(Choice band) => band == Broadcast ? 98e6 : band == Texts ? SimulatedText.Center : SimulatedBand.Center;

    private void Process(ReadOnlySpan<float> iq, double center, int rate)
    {
        // The rate of a radio is certain only when its samples come.
        if (rate != _rate)
        {
            if (Interlocked.Exchange(ref _newRate, rate) != rate) Dispatcher.BeginInvoke(() => ShowBand(center, rate));
            return;
        }
        if (center != Center)
        {
            Volatile.Write(ref _center, center);
            Dispatcher.BeginInvoke(OnRetuned);
        }
        lock (_recording) WriteRecording(iq, center);
        lock (_last)
        {
            _last.Enqueue(iq.ToArray());
            while (_last.Count > 30) _last.Dequeue();
        }
        if (iq.Length >= 2 * FftSize)
        {
            _spectrum.Compute(iq, _levels);
            Spectrum.Push(_levels, center, rate);
            foreach (var display in Followers) display.Push(_levels, center, rate);
        }
        var receiver = _receiver;
        var sound = receiver.Process(iq);
        WriteSound(sound, receiver);
        if (!_elsewhere)
        {
            Sound.Push(sound, receiver.AudioRate, receiver.Channels);
            Scope.Push(sound, receiver.AudioRate, receiver.Channels);
            _output.Write(sound, receiver.AudioRate, receiver.Channels);
            Read(sound, receiver.AudioRate, receiver.Channels);
        }
        WatchThem(iq, center, rate);
        if (_data is not { } data) return;
        // A receiver of its own: what is heard may be anything.
        sound = data.Receiver.Process(iq);
        if (data.Tracker is null) Eye.Push(sound, data.Receiver.AudioRate, 1);
        else
        {
            Points.Push(data.Tracker.Process(sound));
            Eye.Push(data.Tracker.Waveform, data.Receiver.AudioRate, 2);
        }
    }

    private RfDisplay[]? _followers;
    private RfDisplay[] Followers => _followers ??= Dispatcher.Invoke(() => ((Grid)Spectrum.Parent).Children.OfType<RfDisplay>().Where(d => d != Spectrum).ToArray());

    private void Follow()
    {
        if (_taking || !(Spectrum.PassbandHigh > Spectrum.PassbandLow)) return;
        // Beyond what the radio gives: tune it, a little beside, as many have a spike in the middle.
        if (_source is { CanTune: true } source && Math.Abs(Spectrum.TunedFrequency - Center) > 0.45 * _rate) Tune(source, Spectrum.TunedFrequency + _rate / 8.0);
        _receiver.Settings = _receiver.Settings with
        {
            Offset = Spectrum.TunedFrequency - Center, FilterLow = Spectrum.PassbandLow, FilterHigh = Spectrum.PassbandHigh,
        };
        Bar.Settings = _receiver.Settings;
        ForgetData();
        ShowStatus();
    }

    /// <param name="number">0 for many small stations, 1 for a broadcast station in stereo, 2 for text.</param>
    public void ChooseBand(int number) => Band.SelectedIndex = number;

    private void OnBand(object sender, SelectionChangedEventArgs e)
    {
        if (_showing || Band.SelectedItem is not Choice choice) return;
        _ = Choose(choice);
    }

    /// <summary>After choosing another band or source.</summary>
    private void ShowBand() => ShowBand(CenterOf(_simulated), SimulatedBand.Rate);

    private void ShowBand(double center, int rate)
    {
        lock (_last) _last.Clear();
        ShowData(null);
        StopScanning();
        WatchAll(false);
        (_report, Use.IsEnabled, Found.Text) = (null, false, "Tune to a signal, and the analyzer tells what it is and how to receive it.");
        if (rate != _rate)
        {
            _receiver = new Receiver(rate);
            _analyzer = new SignalAnalyzer(rate);
        }
        Volatile.Write(ref _center, center);
        _vfos.Clear();
        bool tunes = _source?.CanTune == true;
        Spectrum.CenterFrequency = Center;
        Spectrum.Span = rate;
        Dial.MinimumFrequency = tunes ? 0 : Center - rate / 2;
        Dial.MaximumFrequency = tunes ? 10e9 : Center + rate / 2;
        // The most likely, by the frequency
        bool broadcast = center is > 87e6 and < 108.5e6 && rate >= 120_000;
        Dial.TuningStep = broadcast ? 100e3 : 500;
        Spectrum.Markers = _source is not null || _simulated == Broadcast ? [] : _simulated == Texts ? [.. SimulatedText.Stations.Select(s => new RfMarker(Center + s.Hz, s.Decoder))] : [.. SimulatedBand.Stations.Select(s => new RfMarker(Center + s.Hz, s.Mode.ToString().ToUpperInvariant()))];
        Sound.MaximumFrequency = broadcast ? 16000 : 4000;
        (_rate, _newRate) = (rate, rate);
        ShowPlan();
        if (broadcast) Listen(_source is null ? 0 : -rate / 8, DemodMode.Wfm);
        else if (_source is not null) Listen(-rate / 8, center > 30e6 ? DemodMode.Nfm : center < 10e6 ? DemodMode.Lsb : DemodMode.Usb);
        else if (_simulated == Texts) Listen(SimulatedText.Stations[1].Hz, SimulatedText.Stations[1].Mode);
        else Listen(SimulatedBand.Stations[1].Hz, SimulatedBand.Stations[1].Mode);
        Dial.FrequencyA = Dial.FrequencyB = Spectrum.TunedFrequency;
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
        _report = iq.Length < _rate / 4 ? null : _analyzer.Analyze(iq, _receiver.Settings.Offset);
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

    private void OnUse(object sender, RoutedEventArgs e) => UseReport();

    internal void UseReport()
    {
        if (_report is not { Settings: { } settings } report) return;
        Take(settings);
        ShowData(report);
    }

    /// <summary>The data signal whose eye and constellation are shown, and the offset it was found with.</summary>
    private sealed record Data(Receiver Receiver, SymbolTracker? Tracker, double Tuned);
    private volatile Data? _data;

    private void ShowData(SignalReport? report)
    {
        _data = null;
        bool points = report is not null && SymbolTracker.HasPoints(report.Kind);
        if (report?.SymbolRate is { } rate && rate * 3 <= 48000 && (points || report.Kind is SignalKind.Fsk2 or SignalKind.Fsk4 or SignalKind.Msk))
        {
            double half = Math.Clamp(report.Bandwidth * 0.75, rate * 0.75, 20e3);
            var settings = ReceiverSettings.For(points ? DemodMode.Raw : DemodMode.Nfm) with { Offset = report.Offset, FilterLow = -half, FilterHigh = half, AudioCutoff = Math.Min(20e3, points ? half : rate), DeEmphasis = 0 };
            Eye.SymbolRate = rate;
            Points.Modulation = report.Kind;
            Eye.Clear();
            Points.Clear();
            Points.Visibility = points ? Visibility.Visible : Visibility.Collapsed;
            _data = new(new(_rate, 48000, settings), points ? new(48000, rate, report.Kind) : null, _receiver.Settings.Offset);
        }
        DataPart.Visibility = _data is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSettings(object? sender, EventArgs e) => Take(Bar.Settings, squelch: true);

    private bool _taking;

    /// <param name="squelch">Takes that too. Otherwise it stays as it is.</param>
    private void Take(ReceiverSettings settings, bool squelch = false)
    {
        // The display changes one property after the other, and would tell of each.
        _taking = true;
        if (!squelch) settings = settings.WithComfortOf(_receiver.Settings);
        Spectrum.TunedFrequency = Center + settings.Offset;
        Spectrum.PassbandLow = settings.FilterLow;
        Spectrum.PassbandHigh = settings.FilterHigh;
        Bar.Settings = _receiver.Settings = settings;
        ForgetData();
        _taking = false;
        ShowStatus();
    }

    /// <summary>Tuned away from the data signal.</summary>
    private void ForgetData()
    {
        if (_data is { } data && Math.Abs(data.Tuned - _receiver.Settings.Offset) > 3000) ShowData(null);
    }

    internal void ShowStatus()
    {
        ShowPlace();
        ShowWatch();
        Status.Text = _problem + RecordingText() + SoundText() + (_scanner is { IsRunning: true, IsStopped: false } ? "Scanning   " : "") + DecoderText() + (_receiver.SquelchOpen ? "" : "Squelched   ") + (_receiver.IsStereo ? "Stereo   " : "")
            + (_receiver.SubTone is { } tone ? $"Tone {tone}   " : "") + (_receiver.NotchedTones is { Count: > 0 } notched ? $"Notched {string.Join(", ", notched.Select(hz => $"{hz:0}"))} Hz   " : "")
            + (_output is { State: SoundState.Waiting, Error: var error } ? $"No sound: {error}   " : "");
        Meter.Level = _receiver.SignalLevel;
        var rds = _receiver.Rds;
        Programme.Text = $"{rds.StationName}   {rds.RadioText}   {rds.ProgramTypeName()}   {rds.Clock:t}";
        Programme.Visibility = rds.ProgramId is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
