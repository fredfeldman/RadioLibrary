using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RadioLibrary.Radio;

/// <summary>Plays a recording of IQ samples as if it came from a radio: SigMF, WAV, or bare samples.</summary>
public sealed class IqPlayer : IqSource
{
    private readonly FileStream _file;
    private readonly long _dataStart;
    private readonly int _size, _rate;
    private readonly List<(long Sample, double Center, DateTimeOffset? Time)> _captures;
    private readonly string _name;
    private long _next;                 // guarded by _file
    private bool _jumped;
    private volatile bool _paused;
    private double _speed = 1;
    private byte[] _bytes = [];
    private float[] _iq = [];
    private long _clockStart;
    private double _due;                // in seconds after it

    /// <summary>Opens a recording made by <see cref="IqRecorder"/> or another program.</summary>
    /// <param name="path">Either file of SigMF, or a WAV file with I left and Q right.</param>
    /// <exception cref="RadioException">It is no such recording.</exception>
    /// <exception cref="IOException">It cannot be read.</exception>
    public IqPlayer(string path) : this(path, null, 0, 0) { }

    /// <summary>Opens a file of nothing but samples.</summary>
    public IqPlayer(string path, IqFormat format, int sampleRate, double centerFrequency = 0) : this(path, (IqFormat?)format, sampleRate, centerFrequency) { }

    private IqPlayer(string path, IqFormat? format, int rate, double center)
    {
        _name = Path.GetFileName(SigMf.BaseOf(path));
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (format is not null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
            _file = OpenFile(path);
            (Format, _rate, _captures) = (format.Value, rate, [(0, center, null)]);
        }
        else if (extension == ".wav")
        {
            _file = OpenFile(path);
            try { (Format, _rate, _dataStart, long length, center) = ReadWav(_file, _name); Length = length; }
            catch { _file.Dispose(); throw; }
            _captures = [(0, center, null)];
        }
        else if (SigMf.BaseOf(path) != path)
        {
            string meta = SigMf.BaseOf(path) + SigMf.MetaExtension;
            if (!File.Exists(meta)) throw new RadioException($"The other half of the recording is missing: {Path.GetFileName(meta)}");
            (Format, _rate, Description, _captures) = SigMf.Read(File.ReadAllText(meta));
            _file = OpenFile(SigMf.BaseOf(path) + SigMf.DataExtension);
        }
        else throw new RadioException("It is neither SigMF nor WAV. For bare samples, their format and rate must be known.");

        _size = IqConvert.BytesPerSample(Format);
        long there = (_file.Length - _dataStart) / _size;
        // One that broke off does not tell its length.
        Length = Length > 0 ? Math.Min(Length, there) : there;
        if (Length == 0) { _file.Dispose(); throw new RadioException("The recording is empty."); }
    }

    private static FileStream OpenFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);

    public override string Name => _name;
    public IqFormat Format { get; }
    /// <summary>What the recording tells about itself.</summary>
    public string? Description { get; }
    /// <summary>In pairs of I and Q.</summary>
    public long Length { get; }
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Length / _rate);
    /// <summary>When it was recorded, if it tells.</summary>
    public DateTimeOffset? RecordedAt => _captures.Count > 0 ? _captures[0].Time : null;

    public override int SampleRate { get => _rate; set { if (value != _rate) throw new NotSupportedException("A recording has the rate it was made with."); } }
    public override bool CanTune => false;
    /// <summary>That of the radio at <see cref="Position"/>.</summary>
    public override double CenterFrequency
    {
        get { lock (_file) return CaptureAt(_next).Center; }
        set { if (value != CenterFrequency) throw new NotSupportedException("A recording cannot be tuned."); }
    }

    /// <summary>Begins again at the end.</summary>
    public bool Loop { get; set; }

    public bool IsPaused { get => _paused; set => _paused = value; }

    /// <summary>1 is as it was. 0 is as fast as the handlers are.</summary>
    public double Speed
    {
        get => Volatile.Read(ref _speed);
        set
        {
            if (!(value is >= 0 and <= 1000)) throw new ArgumentOutOfRangeException(nameof(value));
            Volatile.Write(ref _speed, value);
        }
    }

    /// <summary>Where it plays. Set it at any time.</summary>
    public TimeSpan Position
    {
        get { lock (_file) return TimeSpan.FromSeconds((double)_next / _rate); }
        set { lock (_file) (_next, _jumped) = ((long)Math.Clamp(value.TotalSeconds * _rate, 0, Length), true); }
    }

    private (double Center, long Until) CaptureAt(long sample)
    {
        double center = _captures.Count > 0 ? _captures[0].Center : 0;
        foreach (var capture in _captures)
        {
            if (capture.Sample > sample) return (center, capture.Sample);
            center = capture.Center;
        }
        return (center, long.MaxValue);
    }

    private protected override void Open(CancellationToken stop)
    {
        ObjectDisposedException.ThrowIf(!_file.CanRead, this);
        lock (_file) if (_next >= Length) _next = 0;
        (_clockStart, _due) = (Stopwatch.GetTimestamp(), 0);
    }

    private protected override bool Read(CancellationToken stop)
    {
        if (_paused)
        {
            stop.WaitHandle.WaitOne(20);
            (_clockStart, _due) = (Stopwatch.GetTimestamp(), 0);
            return true;
        }

        int count;
        double center;
        lock (_file)
        {
            if (_next >= Length)
            {
                if (!Loop) return false;
                _next = 0;
            }
            (center, long until) = CaptureAt(_next);
            // One frequency for each block, 30 blocks a second
            count = (int)Math.Min(Math.Max(1, _rate / 30), Math.Min(until, Length) - _next);
            if (_bytes.Length < count * _size) (_bytes, _iq) = (new byte[count * _size], new float[count * 2]);
            _file.Position = _dataStart + _next * _size;
            _file.ReadExactly(_bytes, 0, count * _size);
            _next += count;
            _jumped = false;
        }
        IqConvert.ToFloat(_bytes, Format, _iq.AsSpan(0, count * 2));

        double speed = Speed;
        if (speed > 0)
        {
            double early = _due - Stopwatch.GetElapsedTime(_clockStart).TotalSeconds;
            if (early > 0 && stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(early))) return false;
            // After a long pause of the computer there is nothing to make up for.
            if (early < -1) (_clockStart, _due) = (Stopwatch.GetTimestamp(), 0);
            _due += count / (_rate * speed);
            // Moved while it waited: what it has is from the old place.
            lock (_file) if (_jumped) return true;
        }
        Emit(_iq.AsSpan(0, count * 2), center, _rate);
        return true;
    }

    private protected override void Close() { }

    public override void Dispose()
    {
        base.Dispose();
        _file.Dispose();
    }

    // ── WAV ──

    private static (IqFormat, int, long, long, double) ReadWav(FileStream file, string name)
    {
        var reader = new BinaryReader(file, Encoding.ASCII, true);
        try
        {
            string riff = Four();
            reader.ReadUInt32();
            if (riff is not ("RIFF" or "RF64") || Four() != "WAVE") throw new RadioException("This is no WAV file.");
            IqFormat? format = null;
            int rate = 0, size = 0;
            long data64 = 0;
            double center = 0;
            while (true)
            {
                string chunk = Four();
                long length = reader.ReadUInt32(), start = file.Position;
                if (chunk == "ds64") { reader.ReadInt64(); data64 = reader.ReadInt64(); }
                else if (chunk == "fmt ")
                {
                    int tag = reader.ReadUInt16(), channels = reader.ReadUInt16();
                    rate = reader.ReadInt32();
                    reader.ReadInt32();
                    size = reader.ReadUInt16();
                    int bits = reader.ReadUInt16();
                    // The extended form has the real one in its GUID.
                    if (tag == 0xFFFE && length >= 40) { file.Position = start + 24; tag = reader.ReadUInt16(); }
                    if (channels != 2) throw new RadioException("The file has no two channels for I and Q.");
                    format = (tag, bits) switch
                    {
                        (1, 8) => IqFormat.Cu8, (1, 16) => IqFormat.Cs16, (3, 32) => IqFormat.Cf32,
                        _ => throw new RadioException($"WAV files with {bits} bits of this kind are not supported."),
                    };
                    if (rate <= 0) throw new RadioException("The file has no usable sample rate.");
                }
                else if (chunk == "auxi" && length >= 36) { file.Position = start + 32; center = reader.ReadUInt32(); }
                else if (chunk == "data")
                {
                    if (format is null) throw new RadioException("The file does not tell the format of its samples.");
                    if (length == uint.MaxValue) length = data64;
                    return (format.Value, rate, start, length / size, center != 0 ? center : FrequencyIn(name));
                }
                file.Position = start + length + length % 2;
            }
        }
        catch (EndOfStreamException e) { throw new RadioException("The WAV file is damaged.", e); }

        string Four()
        {
            var four = reader.ReadBytes(4);
            return four.Length == 4 ? Encoding.ASCII.GetString(four) : throw new EndOfStreamException();
        }
    }

    /// <summary>Most programs write it into the name of the file: HDSDR_20260101_120000Z_145000kHz_RF.wav.</summary>
    internal static double FrequencyIn(string name)
    {
        var match = Regex.Match(name, @"(?<![\d.])(\d+(?:\.\d+)?)\s*(k|M|G)?Hz", RegexOptions.IgnoreCase);
        if (!match.Success) return 0;
        double unit = match.Groups[2].Value.ToUpperInvariant() switch { "K" => 1e3, "M" => 1e6, "G" => 1e9, _ => 1 };
        return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * unit;
    }
}
