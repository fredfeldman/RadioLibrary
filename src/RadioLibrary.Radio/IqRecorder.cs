using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RadioLibrary.Radio;

/// <summary>
/// Writes IQ samples to a file: SigMF, which is two files that belong together, or WAV if the name ends so.
/// </summary>
/// <remarks>
/// A recording that breaks off, because the computer did, can still be played. <see cref="Write"/> may be called from any
/// one thread.
/// </remarks>
public sealed class IqRecorder : IDisposable
{
    /// <summary>What does not fit 32 bits needs another header.</summary>
    internal const long WavLimit = uint.MaxValue - 1024L;
    internal const int WavHeader = 12 + 8 + 28 + 8 + 16 + 8 + 164 + 8;

    private readonly FileStream _file;
    private readonly bool _wav;
    private readonly long _limit;
    private readonly int _size;
    private readonly DateTimeOffset _started;
    private readonly string? _description, _hardware;
    private readonly List<(long Sample, double Center, DateTimeOffset Time)> _captures = [];
    private byte[] _bytes = [];
    private bool _disposed;

    /// <param name="path">Ends with .wav, or with .sigmf-data or .sigmf-meta or nothing for SigMF. An existing file is not replaced.</param>
    /// <param name="hardware">The radio, for whoever plays it later.</param>
    /// <exception cref="IOException">There is such a file already, or it cannot be written.</exception>
    public IqRecorder(string path, int sampleRate, double centerFrequency, IqFormat format = IqFormat.Cs16, string? description = null, string? hardware = null)
        : this(path, sampleRate, centerFrequency, format, description, hardware, WavLimit) { }

    internal IqRecorder(string path, int sampleRate, double centerFrequency, IqFormat format, string? description, string? hardware, long wavLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (!double.IsFinite(centerFrequency)) throw new ArgumentOutOfRangeException(nameof(centerFrequency));
        _wav = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase);
        if (_wav && format == IqFormat.Cs8) throw new ArgumentException("WAV has no signed samples of 8 bits. Use Cu8 or Cs16.", nameof(format));
        (SampleRate, Format, _description, _hardware, _limit) = (sampleRate, format, description, hardware, wavLimit);
        _size = IqConvert.BytesPerSample(format);
        _started = DateTimeOffset.UtcNow;
        _captures.Add((0, centerFrequency, _started));

        if (_wav) FilePath = path;
        else
        {
            FilePath = SigMf.BaseOf(path) + SigMf.DataExtension;
            if (File.Exists(MetaPath)) throw new IOException($"There is a file {MetaPath} already.");
        }
        _file = new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 20);
        try { WriteHeader(); }
        catch { _file.Dispose(); throw; }
    }

    /// <summary>The file with the samples.</summary>
    public string FilePath { get; }
    public int SampleRate { get; }
    public IqFormat Format { get; }
    /// <summary>How many pairs of I and Q were written.</summary>
    public long Samples { get; private set; }
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples / SampleRate);
    /// <summary>In bytes.</summary>
    public long FileSize => Samples * _size + (_wav ? WavHeader : 0);
    /// <summary>How many values were beyond -1 to 1, and were cut off. More than a few spoil the recording.</summary>
    public long Clipped { get; private set; }

    private string MetaPath => SigMf.BaseOf(FilePath) + SigMf.MetaExtension;

    /// <summary>Appends samples.</summary>
    /// <param name="iq">I and Q in turn, -1 to 1.</param>
    /// <param name="centerFrequency">Give it if the radio may be retuned during the recording. Only SigMF can tell that.</param>
    /// <exception cref="IOException">The disk is full, or gone.</exception>
    public void Write(ReadOnlySpan<float> iq, double centerFrequency = double.NaN)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (iq.Length % 2 != 0) throw new ArgumentException("I and Q come in pairs.", nameof(iq));
        if (iq.IsEmpty) return;
        if (!double.IsNaN(centerFrequency) && centerFrequency != _captures[^1].Center)
        {
            if (_wav) throw new InvalidOperationException("A WAV file has one frequency. Begin another one, or use SigMF.");
            if (Samples == 0) _captures.Clear();
            _captures.Add((Samples, centerFrequency, DateTimeOffset.UtcNow));
            WriteMeta();
        }
        int length = iq.Length / 2 * _size;
        if (_bytes.Length < length) _bytes = new byte[length];
        Clipped += IqConvert.FromFloat(iq, Format, _bytes);
        _file.Write(_bytes, 0, length);
        Samples += iq.Length / 2;
    }

    private void WriteHeader()
    {
        if (_wav) _file.Write(Header());
        else WriteMeta();
    }

    private void WriteMeta() => File.WriteAllText(MetaPath, SigMf.Write(Format, SampleRate, _description, _hardware, _captures));

    private byte[] Header()
    {
        var h = new byte[WavHeader];
        long data = Samples * _size, riff = WavHeader - 8 + data;
        bool large = riff > _limit;
        int at = 0;
        void Text(string s) { Encoding.ASCII.GetBytes(s).CopyTo(h, at); at += 4; }
        void Int(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(at), v); at += 4; }
        void Short(int v) { BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(at), (ushort)v); at += 2; }
        void Long(long v) { BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(at), v); at += 8; }
        void Time(DateTime t) { foreach (int v in new[] { t.Year, t.Month, (int)t.DayOfWeek, t.Day, t.Hour, t.Minute, t.Second, t.Millisecond }) Short(v); }

        // RF64 (EBU Tech 3306) begins with the same length, so the room is kept.
        Text(large ? "RF64" : "RIFF"); Int(large ? uint.MaxValue : (uint)riff); Text("WAVE");
        Text(large ? "ds64" : "JUNK"); Int(28);
        if (large) { Long(riff); Long(data); Long(Samples); Int(0); } else at += 28;
        int bits = _size * 4;
        Text("fmt "); Int(16); Short(Format == IqFormat.Cf32 ? 3 : 1); Short(2); Int((uint)SampleRate); Int((uint)(SampleRate * _size)); Short(_size); Short(bits);
        // Where the other programs look for the frequency
        Text("auxi"); Int(164);
        int next = at + 164;
        Time(_started.UtcDateTime); Time(_started.UtcDateTime + Duration);
        double center = Math.Round(_captures[^1].Center);
        Int(center is >= 0 and <= uint.MaxValue ? (uint)center : 0); Int((uint)SampleRate); Int(0); Int((uint)SampleRate);
        at = next;
        Text("data"); Int(large ? uint.MaxValue : (uint)data);
        return h;
    }

    /// <summary>Ends the recording.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_wav)
            {
                _file.Flush();
                _file.Position = 0;
                _file.Write(Header());
            }
        }
        finally { _file.Dispose(); }
    }
}

/// <summary>The part of SigMF 1.2 that a recording needs. https://sigmf.org</summary>
internal static class SigMf
{
    public const string DataExtension = ".sigmf-data", MetaExtension = ".sigmf-meta";

    public static string BaseOf(string path)
    {
        foreach (string extension in new[] { DataExtension, MetaExtension })
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return path[..^extension.Length];
        return path;
    }

    public static string Write(IqFormat format, int rate, string? description, string? hardware, IEnumerable<(long Sample, double Center, DateTimeOffset Time)> captures)
    {
        var global = new Dictionary<string, object>
        {
            ["core:datatype"] = format switch { IqFormat.Cu8 => "cu8", IqFormat.Cs8 => "ci8", IqFormat.Cs16 => "ci16_le", _ => "cf32_le" },
            ["core:sample_rate"] = rate,
            ["core:version"] = "1.2.0",
            ["core:num_channels"] = 1,
            ["core:recorder"] = "RadioLibrary",
        };
        if (!string.IsNullOrEmpty(description)) global["core:description"] = description;
        if (!string.IsNullOrEmpty(hardware)) global["core:hw"] = hardware;
        var list = captures.Select(c => new Dictionary<string, object>
        {
            ["core:sample_start"] = c.Sample, ["core:frequency"] = c.Center,
            ["core:datetime"] = c.Time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        });
        return JsonSerializer.Serialize(new { global, captures = list, annotations = Array.Empty<object>() }, new JsonSerializerOptions { WriteIndented = true });
    }

    public static (IqFormat Format, int Rate, string? Description, List<(long Sample, double Center, DateTimeOffset? Time)> Captures) Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var global = document.RootElement.GetProperty("global");
            string type = global.GetProperty("core:datatype").GetString() ?? "";
            var format = type switch
            {
                "cu8" => IqFormat.Cu8, "ci8" => IqFormat.Cs8, "ci16_le" => IqFormat.Cs16, "cf32_le" => IqFormat.Cf32,
                _ => throw new RadioException($"Samples of the type {type} are not supported."),
            };
            if (global.TryGetProperty("core:num_channels", out var channels) && channels.GetInt32() != 1) throw new RadioException("The recording has several channels.");
            if (!global.TryGetProperty("core:sample_rate", out var rate)) throw new RadioException("The recording does not tell its sample rate.");
            double hz = rate.GetDouble();
            if (!(hz is >= 1 and <= int.MaxValue)) throw new RadioException("The recording has no usable sample rate.");
            string? description = global.TryGetProperty("core:description", out var d) ? d.GetString() : null;

            var captures = new List<(long, double, DateTimeOffset?)>();
            double center = 0;
            if (document.RootElement.TryGetProperty("captures", out var list))
                foreach (var c in list.EnumerateArray())
                {
                    if (c.TryGetProperty("core:header_bytes", out var header) && header.GetInt64() != 0) throw new RadioException("Recordings with headers between the samples are not supported.");
                    if (c.TryGetProperty("core:frequency", out var f)) center = f.GetDouble();
                    DateTimeOffset? time = c.TryGetProperty("core:datetime", out var t) && DateTimeOffset.TryParse(t.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
                    captures.Add((c.TryGetProperty("core:sample_start", out var s) ? s.GetInt64() : 0, center, time));
                }
            return (format, (int)Math.Round(hz), description, captures);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new RadioException("The description of the recording is damaged: " + e.Message, e);
        }
    }
}
