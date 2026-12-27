namespace RadioLibrary.Audio;

/// <summary>Takes a block of sound. It is valid until the handler returns.</summary>
/// <param name="samples">-1 to 1, the channels taking turns.</param>
/// <remarks><see cref="SoundOutput.Write"/> is one.</remarks>
public delegate void SoundHandler(ReadOnlySpan<float> samples, int sampleRate, int channels);

/// <summary>How samples of sound are written to a file.</summary>
public enum SoundFormat
{
    /// <summary>16 bits. Every program can play it.</summary>
    Pcm16,
    /// <summary>32-bit floating point, twice as large. Nothing is cut off.</summary>
    Float32,
}

/// <summary>Writes sound to a WAV file: all of it, or only while the squelch is open.</summary>
/// <remarks>
/// The file can be played while it is written, and after the computer broke off: at most the last seconds are missing then.
/// It may be larger than 4 GB. Write from any thread.
/// </remarks>
public sealed class SoundRecorder : IDisposable
{
    private readonly object _lock = new();
    private readonly FileStream _file;
    private readonly long _limit;
    private readonly int _size;
    private long _rest, _headerAt;
    private byte[] _bytes = [];
    private float[] _mixed = [];
    private bool _disposed;

    /// <param name="path">An existing file is not replaced.</param>
    /// <param name="channels">1 or 2. Sound with another number is converted.</param>
    /// <exception cref="IOException">There is such a file already, or it cannot be written.</exception>
    public SoundRecorder(string path, int sampleRate, int channels = 1, SoundFormat format = SoundFormat.Pcm16)
        : this(path, sampleRate, channels, format, Wav.Limit) { }

    internal SoundRecorder(string path, int sampleRate, int channels, SoundFormat format, long limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels), "1 or 2.");
        (FilePath, SampleRate, Channels, Format, _limit) = (path, sampleRate, channels, format, limit);
        _size = channels * (format == SoundFormat.Pcm16 ? 2 : 4);
        _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
        try { WriteHeader(); }
        catch { _file.Dispose(); throw; }
    }

    public string FilePath { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public SoundFormat Format { get; }

    /// <summary>How much was written.</summary>
    public TimeSpan Duration { get { lock (_lock) return TimeSpan.FromSeconds((double)Frames / SampleRate); } }
    /// <summary>In bytes.</summary>
    public long FileSize { get { lock (_lock) return Wav.HeaderSize + Frames * _size; } }
    /// <summary>With 16 bits, how many values were beyond -1 to 1 and were cut off.</summary>
    public long Clipped { get; private set; }
    /// <summary>Whether it leaves out what comes now, because the squelch is closed.</summary>
    public bool IsWaiting { get; private set; }

    /// <summary>How much is still written after the squelch has closed, so that calls stay apart. Not less than a block, or their ends are missing.</summary>
    public TimeSpan Tail { get; set; } = TimeSpan.FromSeconds(0.5);

    private long Frames { get; set; }

    /// <summary>Appends sound. It must have the <see cref="SampleRate"/> of the file.</summary>
    /// <param name="samples">-1 to 1, the channels taking turns.</param>
    /// <param name="channels">Of <paramref name="samples"/>. It may change at any time, as it does with a receiver.</param>
    /// <param name="isOpen">Give the squelch of the receiver to leave out the silence.</param>
    /// <exception cref="IOException">The disk is full, or gone.</exception>
    public void Write(ReadOnlySpan<float> samples, int channels = 1, bool isOpen = true)
    {
        if (channels is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(channels));
        if (samples.Length % channels != 0) throw new ArgumentException("The last sample does not have all channels.", nameof(samples));
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int frames = samples.Length / channels;
            if (isOpen) _rest = (long)(Math.Max(0, Tail.TotalSeconds) * SampleRate);
            else
            {
                frames = (int)Math.Min(frames, _rest);
                _rest -= frames;
            }
            IsWaiting = !isOpen && _rest == 0;
            if (frames == 0) return;

            samples = Converted(samples[..(frames * channels)], channels);
            int length = frames * _size;
            if (_bytes.Length < length) _bytes = new byte[length];
            Clipped += Wav.FromFloat(samples, Format, _bytes);
            _file.Write(_bytes, 0, length);
            Frames += frames;
            if (Frames - _headerAt >= 2L * SampleRate) WriteHeader();
        }
    }

    private ReadOnlySpan<float> Converted(ReadOnlySpan<float> samples, int channels)
    {
        if (channels == Channels) return samples;
        int frames = samples.Length / channels;
        if (_mixed.Length < frames * Channels) _mixed = new float[frames * Channels];
        for (int n = 0; n < frames; n++)
        {
            // As the loudspeakers have it: of more than two, the first two.
            float left = samples[n * channels], right = channels > 1 ? samples[n * channels + 1] : left;
            if (Channels == 1) _mixed[n] = (left + right) / 2;
            else (_mixed[2 * n], _mixed[2 * n + 1]) = (left, right);
        }
        return _mixed.AsSpan(0, frames * Channels);
    }

    /// <summary>Also now and then in between, so that the length is right if the computer breaks off.</summary>
    private void WriteHeader()
    {
        _file.Position = 0;
        _file.Write(Wav.Header(Frames, SampleRate, Channels, Format, _limit));
        _file.Position = Wav.HeaderSize + Frames * _size;
        _file.Flush();
        _headerAt = Frames;
    }

    /// <summary>Ends the recording.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            try { WriteHeader(); }
            finally { _file.Dispose(); }
        }
    }
}
