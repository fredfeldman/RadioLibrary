using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RadioLibrary.Audio;
using RadioLibrary.Dsp;
using RadioLibrary.Radio;

namespace RadioLibrary.Demo;

/// <summary>Sound to a file and from elsewhere, and many receivers at once.</summary>
public partial class ReceiverPage
{
    // ── To a file ──

    private SoundRecorder? _soundRecorder;

    private void OnRecordSound(object sender, RoutedEventArgs e)
    {
        if (_soundRecorder is not null) { StopSoundRecording(); return; }
        var dialog = new SaveFileDialog
        {
            Title = "Record the sound", Filter = "WAV|*.wav", OverwritePrompt = false,
            FileName = FormattableString.Invariant($"{DateTime.UtcNow:yyyyMMdd_HHmmss}Z_{Spectrum.TunedFrequency / 1e3:0.0}kHz_sound"),
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var recorder = new SoundRecorder(dialog.FileName, _receiver.AudioRate, _receiver.Channels);
            lock (_recording) _soundRecorder = recorder;
            RecordSound.Content = "Stop recording";
            Say("");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Say(x.Message); }
    }

    /// <summary>On the thread of the samples.</summary>
    private void WriteSound(ReadOnlySpan<float> sound, Receiver receiver)
    {
        lock (_recording)
        {
            if (_soundRecorder is not { } recorder || recorder.SampleRate != receiver.AudioRate) return;
            try { recorder.Write(sound, receiver.Channels, receiver.SquelchOpen || !_onlyOpen); }
            catch (IOException e) { Dispatcher.BeginInvoke(() => { StopSoundRecording(); Say("The recording has ended: " + e.Message); }); }
        }
    }

    private volatile bool _onlyOpen;

    private void OnOnlyOpen(object sender, RoutedEventArgs e) => _onlyOpen = OnlyOpen.IsChecked == true;

    private void StopSoundRecording()
    {
        SoundRecorder? recorder;
        lock (_recording) (recorder, _soundRecorder) = (_soundRecorder, null);
        if (recorder is null) return;
        RecordSound.Content = "Record sound…";
        try { recorder.Dispose(); }
        catch (IOException e) { Say(e.Message); }
    }

    private string SoundText() => (_soundRecorder is not { } r ? "" : $"Sound {r.Duration:mm\\:ss}{(r.IsWaiting ? ", waiting" : "")}{(r.Clipped > 0 ? ", too loud" : "")}   ")
        + (_input is not { } input ? "" : input.Error is { } error ? error + "   " : $"Input {Math.Max(-99, input.Level):0} dB   ");

    // ── From elsewhere, instead of the receiver ──

    private static readonly SoundDevice FromReceiver = new("", "Sound of the receiver", false), FromFile = new("file", "Sound of a file…", false);

    private SoundInput? _input;
    private SoundPlayer? _player;
    private volatile bool _elsewhere;
    private volatile int _elsewhereRate = 48000;
    private float[] _mono = [];

    private void OnEars(object? sender, EventArgs e)
    {
        var chosen = Ears.SelectedItem as SoundDevice;
        _listing = true;
        Ears.ItemsSource = new[] { FromReceiver, FromFile }.Concat(SoundInput.Devices()).ToArray();
        Ears.SelectedItem = Ears.Items.OfType<SoundDevice>().FirstOrDefault(d => d.Id == chosen?.Id) ?? FromReceiver;
        _listing = false;
    }

    private void OnEar(object sender, SelectionChangedEventArgs e)
    {
        if (_listing || Ears.SelectedItem is not SoundDevice device) return;
        CloseEars();
        if (device == FromFile)
        {
            var dialog = new OpenFileDialog { Title = "Open sound", Filter = "WAV|*.wav" };
            if (dialog.ShowDialog() == true) HearFile(dialog.FileName);
            else Ears.SelectedItem = FromReceiver;
        }
        else if (device != FromReceiver)
        {
            _input = new SoundInput { DeviceId = device.Id };
            _input.Samples += Hear;
            _input.Start();
            HearElsewhere(_input.SampleRate);
        }
        else OnDecoder(this, new());
    }

    private void HearFile(string path)
    {
        try
        {
            var player = new SoundPlayer(path);
            if (player.SampleRate < 8000)
            {
                player.Dispose();
                throw new InvalidDataException("The decoders need sound at 8 kHz or more.");
            }
            _player = player;
            player.Samples += Hear;
            player.Samples += _output.Write;
            player.Stopped += error => Dispatcher.BeginInvoke(() => { if (_player == player) Say(error?.Message ?? "The end."); });
            HearElsewhere(player.SampleRate);
            player.Start();
            Say("");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Say(e.Message);
            Ears.SelectedItem = FromReceiver;
        }
    }

    private void HearElsewhere(int rate)
    {
        (_elsewhereRate, _elsewhere) = (rate, true);
        // Made for the rate
        OnDecoder(this, new());
    }

    /// <summary>On the thread of the device or the player.</summary>
    private void Hear(ReadOnlySpan<float> sound, int rate, int channels)
    {
        Sound.Push(sound, rate, channels);
        Scope.Push(sound, rate, channels);
        if (channels > 1)
        {
            int frames = sound.Length / channels;
            if (_mono.Length < frames) _mono = new float[frames];
            for (int n = 0; n < frames; n++) _mono[n] = (sound[n * channels] + sound[n * channels + 1]) / 2;
            sound = _mono.AsSpan(0, frames);
        }
        Read(sound, rate, 1);
    }

    private void CloseEars()
    {
        _elsewhere = false;
        _input?.Dispose();
        _player?.Dispose();
        (_input, _player) = (null, null);
    }

    // ── Many receivers at once ──

    private sealed record Watched(Memory Memory, Channelizer.Channel Channel, Receiver Receiver);
    private sealed record Watch(Channelizer Channelizer, Watched[] All, int Rate);
    private volatile Watch? _watch;

    internal void SetSquelch(double level) => Take(_receiver.Settings with { Squelch = level }, squelch: true);

    private void OnWatch(object sender, RoutedEventArgs e) => WatchAll(WatchBox.IsChecked == true);

    /// <summary>Listens to all memories that are in what is received, and tells who is on the air.</summary>
    internal void WatchAll(bool on)
    {
        _watch = null;
        WatchBox.IsChecked = false;
        Heard.Text = "";
        if (!on) return;
        if (double.IsNaN(_receiver.Settings.Squelch)) { Say("Set the squelch first, so that it knows when somebody is there."); return; }
        var near = Memories.Where(m => Math.Abs(m.Frequency - Center) < 0.48 * _rate).Select(m => (Memory: m, Settings: m.ToSettings(Center)))
            .Select(m => (m.Memory, m.Settings, Width: 2 * Math.Max(Math.Abs(m.Settings.FilterLow), Math.Abs(m.Settings.FilterHigh)))).Where(m => m.Width <= _rate / 5.0).ToArray();
        if (near.Length == 0) { Say("None of the memories is in what is received."); return; }
        var channelizer = new Channelizer(_rate, near.Max(m => m.Width));
        _watch = new(channelizer, [.. near.Select(m => new Watched(m.Memory, channelizer.Add(m.Settings.Offset), new(channelizer.ChannelRate, 8000, m.Settings with { Offset = 0 })))], _rate);
        WatchBox.IsChecked = true;
        Say("");
    }

    /// <summary>On the thread of the samples.</summary>
    private void WatchThem(ReadOnlySpan<float> iq, double center, int rate)
    {
        if (_watch is not { } watch || watch.Rate != rate) return;
        double squelch = _receiver.Settings.Squelch;
        // The radio may have been tuned meanwhile.
        foreach (var one in watch.All) one.Channel.Offset = one.Memory.Frequency - center;
        watch.Channelizer.Process(iq);
        foreach (var one in watch.All)
        {
            if (!one.Receiver.Settings.Squelch.Equals(squelch)) one.Receiver.Settings = one.Receiver.Settings with { Squelch = squelch };
            one.Receiver.Process(one.Channel.Samples);
        }
    }

    private void ShowWatch()
    {
        if (_watch is { } watch) Heard.Text = watch.All.Where(w => w.Receiver.SquelchOpen).Select(w => w.Memory.Name).ToArray() is { Length: > 0 } names ? "On the air: " + string.Join(", ", names) : "Nobody is on the air.";
    }
}
