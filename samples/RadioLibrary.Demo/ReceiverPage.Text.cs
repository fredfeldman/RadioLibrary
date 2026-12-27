using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using RadioLibrary.Dsp;
using RadioLibrary.Radio;

namespace RadioLibrary.Demo;

/// <summary>Decoders for text, the memories, the scanner and the band plan.</summary>
public partial class ReceiverPage
{
    // ── Decoders ──

    /// <summary>One of the two.</summary>
    private sealed record Reader(string Name, TextDecoder? Text, PacketDecoder? Packets, int Rate);

    private const string NoDecoder = "No decoder";
    private static readonly string[] Decoders = [NoDecoder, "Morse", "RTTY", "RTTY, reversed", "PSK31", "Packet, 1200 baud", "Packet, 300 baud"];

    private volatile Reader? _reader;

    /// <param name="tone">In Hz, where the signal is in the sound. Null is the usual place.</param>
    private static Reader? MakeReader(string name, int rate, double? tone) => name switch
    {
        "Morse" => new(name, new CwDecoder(rate, tone ?? 700), null, rate),
        "RTTY" => new(name, new RttyDecoder(rate, tone ?? 2210), null, rate),
        "RTTY, reversed" => new(name, new RttyDecoder(rate, tone ?? 2210) { IsReversed = true }, null, rate),
        "PSK31" => new(name, new Psk31Decoder(rate, tone ?? 1000), null, rate),
        "Packet, 1200 baud" => new(name, null, new(rate), rate),
        "Packet, 300 baud" => new(name, null, new(rate, 300, (tone ?? 1700) - 100, (tone ?? 1700) + 100), rate),
        _ => null,
    };

    public void Decode(string name)
    {
        ToneBox.Text = "";
        if ((string?)DecoderBox.SelectedItem == name) OnDecoder(this, new());
        else DecoderBox.SelectedItem = name;
    }

    private void OnDecoder(object sender, RoutedEventArgs e)
    {
        if (DecoderBox.SelectedItem is not string name) return;
        double? tone = double.TryParse(ToneBox.Text, out double hz) && hz is >= 300 and <= 4000 ? hz : null;
        _reader = MakeReader(name, _elsewhere ? _elsewhereRate : _receiver.AudioRate, tone);
        if (TextBox.Text.Length > 0 && !TextBox.Text.EndsWith('\n')) TextBox.AppendText("\n");
        ShowStatus();
    }

    private void OnClearText(object sender, RoutedEventArgs e) => TextBox.Clear();

    /// <summary>On the thread of the samples.</summary>
    private void Read(ReadOnlySpan<float> sound, int rate, int channels)
    {
        if (_reader is not { } reader || channels != 1 || reader.Rate != rate) return;
        string text = reader.Text?.Process(sound) ?? string.Concat(reader.Packets!.Process(sound).Select(Tell));
        if (text != "") Dispatcher.BeginInvoke(() => Write(text));
    }

    private static string Tell(Ax25Frame frame)
    {
        var p = AprsPacket.Parse(frame);
        string what = p.Kind == AprsKind.Other ? "" : $"\n    {p.Kind} {p.Name}"
            + (double.IsNaN(p.Latitude) ? "" : FormattableString.Invariant($"  {p.Latitude:0.0000}, {p.Longitude:0.0000}"))
            + (p.Speed is > 0 and var speed ? $"  {speed:0} km/h" : "") + (double.IsNaN(p.Altitude) ? "" : $"  {p.Altitude:0} m")
            + (p.Weather is { } w ? $"  {w.Temperature:0.#} °C, {w.Humidity:0} %, {w.Pressure:0} hPa" : "") + (p.Addressee is { } to ? $"  to {to}" : "") + (p.Text == "" ? "" : "  " + p.Text);
        return frame + what + "\n";
    }

    private void Write(string text)
    {
        // Some end their lines with just the one, and some with both.
        foreach (char c in text.Replace("\r\n", "\n").Replace('\r', '\n'))
            if (c != '\b') TextBox.AppendText(c.ToString());
            else if (TextBox.Text.Length > 0) TextBox.Text = TextBox.Text[..^1];
        if (TextBox.Text.Length > 20_000) TextBox.Text = TextBox.Text[^10_000..];
        TextBox.ScrollToEnd();
    }

    private string DecoderText() => _reader?.Text switch
    {
        CwDecoder { HasSignal: true } cw => $"Morse at {cw.Pitch:0} Hz{(double.IsNaN(cw.Speed) ? "" : $", {cw.Speed:0} words a minute")}   ",
        Psk31Decoder { HasSignal: true } psk => $"PSK31 at {psk.Frequency:0} Hz   ",
        { HasSignal: true } => $"{_reader!.Name}   ",
        _ => "",
    };

    // ── Memories and scanner ──

    private readonly Scanner _scanner = new() { SettleTime = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool _listing;

    private void StartText()
    {
        DecoderBox.ItemsSource = Decoders;
        DecoderBox.SelectedIndex = 0;
        ShowMemories([
            .. SimulatedBand.Stations.Select((s, n) => new Memory { Name = $"Station {n + 1}", Frequency = SimulatedBand.Center + s.Hz, Mode = s.Mode, Group = "Simulated", ToneSquelch = s.Mode == DemodMode.Nfm ? SubTone.Ctcss(100) : null }),
            new() { Name = "Nobody", Frequency = SimulatedBand.Center + 22.5e3, Group = "Simulated" },
        ]);
        _scanner.Tune += m => Go(m, true);
        _scanTimer.Tick += (_, _) => { _scanner.Update(_receiver.SquelchOpen); ShowScanner(); };
        Unloaded += (_, _) => StopScanning();
    }

    private IEnumerable<Memory> Memories => MemoryList.Items.OfType<Memory>();

    private void ShowMemories(IEnumerable<Memory> memories)
    {
        _listing = true;
        MemoryList.ItemsSource = memories.ToArray();
        _listing = false;
        StopScanning();
        WatchAll(false);
    }

    private void OnMemory(object sender, SelectionChangedEventArgs e)
    {
        if (_listing || MemoryList.SelectedItem is not Memory memory) return;
        StopScanning();
        Go(memory, false);
    }

    private void Go(Memory memory, bool scanning)
    {
        if (Math.Abs(memory.Frequency - Center) > 0.45 * _rate)
        {
            if (_source is not { CanTune: true } source)
            {
                if (!scanning) Say($"{memory.Frequency / 1e6:0.0000} MHz is not in what is received.");
                return;
            }
            Tune(source, memory.Frequency + _rate / 8.0);
        }
        var settings = memory.ToSettings(Center);
        Take(settings.WithComfortOf(_receiver.Settings) with { ToneSquelch = settings.ToneSquelch }, squelch: true);
        if (!scanning) return;
        _listing = true;
        MemoryList.SelectedItem = memory;
        MemoryList.ScrollIntoView(memory);
        _listing = false;
    }

    private void OnScan(object sender, RoutedEventArgs e)
    {
        if (_scanner.IsRunning) { StopScanning(); return; }
        if (double.IsNaN(_receiver.Settings.Squelch))
        {
            Say("Set the squelch first, so that the scanner knows when it is silent.");
            return;
        }
        // What the radio cannot reach is left out.
        _scanner.Places = [.. Memories.Where(m => _source is { CanTune: true } || Math.Abs(m.Frequency - Center) <= 0.45 * _rate)];
        if (_scanner.Places.Count == 0) { Say("None of the memories is in what is received."); return; }
        Say("");
        _scanner.Start();
        _scanTimer.Start();
        ShowScanner();
    }

    private void StopScanning()
    {
        _scanTimer.Stop();
        _scanner.Stop();
        ShowScanner();
    }

    private void ShowScanner()
    {
        Scan.Content = _scanner.IsRunning ? "Stop" : "Scan";
        Next.IsEnabled = _scanner.IsRunning;
    }

    private void OnNext(object sender, RoutedEventArgs e) => _scanner.Next();

    private void OnAddMemory(object sender, RoutedEventArgs e)
    {
        var now = _receiver.Settings;
        double hz = Spectrum.TunedFrequency;
        string name = _plan.Spots.Where(s => Math.Abs(s.Frequency - hz) < 50).Select(s => s.Name).FirstOrDefault() ?? _plan.At(hz).FirstOrDefault()?.Name ?? "";
        ShowMemories(Memories.Append(new() { Name = name, Frequency = hz, Mode = now.Mode, FilterLow = now.FilterLow, FilterHigh = now.FilterHigh, ToneSquelch = now.ToneSquelch }));
    }

    private void OnRemoveMemory(object sender, RoutedEventArgs e)
    {
        int at = MemoryList.SelectedIndex;
        if (at >= 0) ShowMemories(Memories.Where((_, n) => n != at));
    }

    private void OnOpenMemories(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Open memories", Filter = "Memories|*.json;*.csv" };
        if (dialog.ShowDialog() != true) return;
        try { ShowMemories(MemoryFile.Load(dialog.FileName)); Say(""); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or FormatException) { Say(x.Message); }
    }

    private void OnSaveMemories(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Save memories", Filter = "Memories|*.json|For CHIRP|*.csv", FileName = "memories" };
        if (dialog.ShowDialog() != true) return;
        try { MemoryFile.Save(dialog.FileName, Memories); Say(""); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Say(x.Message); }
    }

    // ── Band plan ──

    private readonly BandPlan _plan = BandPlan.For(System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName switch
    {
        "US" or "CA" or "MX" or "BR" or "AR" or "CL" or "CO" or "PE" => ItuRegion.Region2,
        "AU" or "NZ" or "JP" or "CN" or "KR" or "IN" or "ID" or "TH" or "MY" or "PH" or "VN" => ItuRegion.Region3,
        _ => ItuRegion.Region1,
    });

    private static readonly Dictionary<BandUse, Brush> Colors = new (BandUse Use, uint Color)[]
    {
        (BandUse.Other, 0x4A5060), (BandUse.Amateur, 0x2F6B4F), (BandUse.Broadcast, 0x7A4B2A), (BandUse.Air, 0x2F5F8A), (BandUse.Marine, 0x2A6F7A), (BandUse.Satellite, 0x5B4A8A),
        (BandUse.Personal, 0x7A6A2A), (BandUse.Data, 0x70405F),
    }.ToDictionary(c => c.Use, c =>
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(c.Color >> 16), (byte)(c.Color >> 8), (byte)c.Color));
        brush.Freeze();
        return (Brush)brush;
    });

    /// <summary>Where the station is that is received.</summary>
    private void ShowPlan()
    {
        var near = _plan.Between(Center - _rate, Center + _rate);
        Strip.Bands = near.Bands.Select(b => new RfBand(b.Start, b.Stop, b.Name, Colors[b.Use])).ToArray();
        Strip.Markers = near.Spots.Select(s => new RfMarker(s.Frequency, s.Name)).ToArray();
    }

    /// <summary>A click on a spot takes its mode too.</summary>
    private bool TakeSpot(double hz)
    {
        if (_plan.Spots.FirstOrDefault(s => s.Frequency == hz) is not { } spot) return false;
        Listen(hz - Center, spot.Mode);
        return true;
    }
}
