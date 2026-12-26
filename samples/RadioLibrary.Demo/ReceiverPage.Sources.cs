using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RadioLibrary.Radio;

namespace RadioLibrary.Demo;

/// <summary>Where the samples come from, and where they are kept.</summary>
public partial class ReceiverPage
{
    /// <param name="Open">Null for the simulated ones.</param>
    private sealed record Choice(string Name, Func<IqSource>? Open)
    {
        public override string ToString() => Name;
    }

    private static readonly Choice TwoWay = new("Two-way radio (simulated)", null), Broadcast = new("FM broadcast (simulated)", null), Texts = new("Text by radio (simulated)", null);

    private volatile IqSource? _source;
    private volatile bool _choosing;
    private bool _showing;
    private int _newRate = SimulatedBand.Rate;
    private string _problem = "";

    /// <summary>Fills the list and leaves the choice as it is.</summary>
    private void ShowSources(IEnumerable<Choice> found)
    {
        _showing = true;
        var chosen = Band.SelectedItem as Choice ?? TwoWay;
        Band.ItemsSource = new[] { TwoWay, Broadcast, Texts }.Concat(found).Concat([chosen]).DistinctBy(c => c.Name).ToArray();
        Band.SelectedItem = Band.Items.OfType<Choice>().First(c => c.Name == chosen.Name);
        _showing = false;
    }

    private async void OnFind(object sender, RoutedEventArgs e)
    {
        Find.IsEnabled = false;
        Say("Looking for radios…");
        var found = new List<Choice>();
        // Each by itself: one that fails does not hide the others.
        var soapy = Task.Run(() =>
        {
            // SkyRoof brings SoapySDR along.
            string skyRoof = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Afreet", "SkyRoof");
            if (!SoapySource.IsAvailable && File.Exists(Path.Combine(skyRoof, "SoapySDR.dll"))) SoapySource.LibraryFolder = skyRoof;
            return SoapySource.IsAvailable ? SoapySource.Devices().Select(d => new Choice(d.Label, () => new SoapySource(d) { CenterFrequency = 98.25e6 + 2e6 / 8 })) : [];
        });
        var flex = FlexSource.FindAsync(TimeSpan.FromSeconds(2.5));
        try { found.AddRange(await soapy); }
        catch (Exception x) when (x is RadioException or InvalidOperationException) { Say(x.Message); }
        try { found.AddRange((await flex).Select(r => new Choice(r.ToString(), () => new FlexSource(r) { CenterFrequency = 14.1e6 }))); }
        catch (System.Net.Sockets.SocketException x) { Say(x.Message); }
        found.Add(new("rtl_tcp on this computer", () => new RtlTcpSource { CenterFrequency = 98.25e6 }));
        ShowSources(found);
        Say(found.Count == 1 ? "No radios found." : $"{found.Count - 1} found. Choose one in the list.");
        Find.IsEnabled = true;
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Open a recording of IQ samples", Filter = "Recordings|*.sigmf-meta;*.sigmf-data;*.wav" };
        if (dialog.ShowDialog() != true) return;
        string file = dialog.FileName;
        var choice = new Choice(Path.GetFileName(file), () => new IqPlayer(file) { Loop = true });
        ShowSources(Band.Items.OfType<Choice>().Where(c => c.Name != choice.Name).Append(choice).ToArray());
        Band.SelectedItem = choice;
    }

    private async Task Choose(Choice choice)
    {
        // Radios take a while, and one after the other.
        Band.IsEnabled = false;
        _choosing = true;
        StopRecording();
        Say("");
        var old = _source;
        _source = null;
        try
        {
            if (old is not null) await Task.Run(old.Dispose);
            if (choice.Open is not null)
            {
                Say($"Opening {choice.Name}…");
                IqSource? source = null;
                try
                {
                    source = await Task.Run(choice.Open);
                    _source = source;
                    ShowBand(source.CenterFrequency, source.SampleRate);
                    source.Samples += Process;
                    source.Stopped += error => Dispatcher.BeginInvoke(() => { if (_source == source) Say(error is null ? "The end." : $"Stopped: {error.Message}"); });
                    await Task.Run(source.Start);
                    Say("");
                }
                catch (Exception e) when (e is RadioException or IOException or UnauthorizedAccessException)
                {
                    source?.Dispose();
                    Say(e.Message);
                }
            }
            else
            {
                _simulated = choice;
                ShowBand();
            }
            var now = _source;
            GainPanel.Visibility = now is SoapySource or RtlTcpSource ? Visibility.Visible : Visibility.Collapsed;
            GainAuto.IsChecked = true;
            if (now is SoapySource { GainRange.High: > 0 } soapy) (Gain.Minimum, Gain.Maximum) = soapy.GainRange;
            PlayPanel.Visibility = now is IqPlayer ? Visibility.Visible : Visibility.Collapsed;
            Pause.IsChecked = false;
        }
        finally
        {
            _choosing = false;
            Band.IsEnabled = true;
        }
    }

    private void Say(string problem)
    {
        _problem = problem == "" ? "" : problem + "   ";
        ShowStatus();
    }

    // ── Tuning and gain ──

    private void Tune(IqSource source, double center)
    {
        try { source.CenterFrequency = Math.Round(center); }
        catch (Exception e) when (e is RadioException or ArgumentOutOfRangeException) { Say(e.Message); return; }
        // The next samples may still be from the old place, and then this is corrected by them.
        Volatile.Write(ref _center, Math.Round(center));
        Spectrum.CenterFrequency = Center;
        ShowPlan();
    }

    private void OnRetuned()
    {
        Spectrum.CenterFrequency = Center;
        ShowPlan();
        _receiver.Settings = _receiver.Settings with { Offset = Spectrum.TunedFrequency - Center };
    }

    private void OnGain(object sender, RoutedEventArgs e)
    {
        double? gain = GainAuto.IsChecked == true ? null : Gain.Value;
        try
        {
            if (_source is SoapySource soapy) soapy.Gain = gain;
            if (_source is RtlTcpSource rtl) rtl.Gain = gain;
        }
        catch (RadioException x) { Say(x.Message); }
    }

    private void OnGainMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _choosing) return;
        GainAuto.IsChecked = false;
        OnGain(sender, e);
    }

    // ── Playing ──

    private bool _placing;

    private void ShowPlace()
    {
        if (_source is not IqPlayer player || Place.IsMouseCaptureWithin) return;
        _placing = true;
        Place.Value = player.Position / player.Duration;
        _placing = false;
    }

    private void OnPlace(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_placing && _source is IqPlayer player) player.Position = player.Duration * Place.Value;
    }

    private void OnPause(object sender, RoutedEventArgs e)
    {
        if (_source is IqPlayer player) player.IsPaused = Pause.IsChecked == true;
    }

    // ── Recording ──

    private readonly object _recording = new();
    private IqRecorder? _recorder;

    private void OnRecord(object sender, RoutedEventArgs e)
    {
        if (_recorder is not null) { StopRecording(); return; }
        var dialog = new SaveFileDialog
        {
            Title = "Record IQ samples", Filter = "SigMF|*.sigmf-data|WAV|*.wav", OverwritePrompt = false,
            FileName = FormattableString.Invariant($"{DateTime.UtcNow:yyyyMMdd_HHmmss}Z_{Center / 1e3:0}kHz"),
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var recorder = new IqRecorder(dialog.FileName, _rate, Center, hardware: _source?.Name ?? "Simulated");
            lock (_recording) _recorder = recorder;
            Record.Content = "Stop recording";
            Say("");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Say(x.Message); }
    }

    /// <summary>On the thread of the samples.</summary>
    private void WriteRecording(ReadOnlySpan<float> iq, double center)
    {
        if (_recorder is null) return;
        try { _recorder.Write(iq, center); }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            Dispatcher.BeginInvoke(() => { StopRecording(); Say("The recording has ended: " + e.Message); });
        }
    }

    private void StopRecording()
    {
        IqRecorder? recorder;
        lock (_recording) (recorder, _recorder) = (_recorder, null);
        if (recorder is null) return;
        Record.Content = "Record…";
        try { recorder.Dispose(); }
        catch (IOException e) { Say(e.Message); }
    }

    private string RecordingText() => _recorder is not { } r ? "" : $"Recording {r.Duration:mm\\:ss}, {r.FileSize / 1e6:0} MB{(r.Clipped > 0 ? ", too loud" : "")}   ";
}
