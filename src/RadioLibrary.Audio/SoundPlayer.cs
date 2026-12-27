using System.Diagnostics;

namespace RadioLibrary.Audio;

/// <summary>Plays a WAV file: to a <see cref="SoundOutput"/>, or to a decoder.</summary>
public sealed class SoundPlayer : IDisposable
{
    private readonly object _lock = new();
    private readonly FileStream _file;
    private readonly Wav.Info _info;
    private readonly long _length;      // in frames, as _next
    private long _next;                 // guarded by _file
    private bool _jumped;
    private volatile bool _paused;
    private double _speed = 1;
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private bool _disposed;

    /// <summary>Opens a file of <see cref="SoundRecorder"/> or another program: 8 to 32 bits or floating point, any rate and number of channels.</summary>
    /// <exception cref="InvalidDataException">It is no WAV file, or one that is compressed.</exception>
    /// <exception cref="IOException">It cannot be read.</exception>
    public SoundPlayer(string path)
    {
        Name = Path.GetFileName(path);
        _file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        try
        {
            _info = Wav.Read(_file);
            long there = (_file.Length - _info.Start) / _info.Size, told = _info.Length / _info.Size;
            // One that broke off does not tell its length.
            _length = told > 0 ? Math.Min(told, there) : there;
            if (_length <= 0) throw new InvalidDataException("There is no sound in the file.");
        }
        catch { _file.Dispose(); throw; }
    }

    /// <summary>That of the file.</summary>
    public string Name { get; }
    public int SampleRate => _info.Rate;
    public int Channels => _info.Channels;
    public TimeSpan Duration => TimeSpan.FromSeconds((double)_length / _info.Rate);
    public bool IsRunning { get { lock (_lock) return _thread is not null; } }

    /// <summary>Begins again at the end.</summary>
    public bool Loop { get; set; }

    public bool IsPaused { get => _paused; set => _paused = value; }

    /// <summary>1 is as it was, to be heard. 0 is as fast as the handlers are, for decoders.</summary>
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
        get { lock (_file) return TimeSpan.FromSeconds((double)_next / _info.Rate); }
        set { lock (_file) (_next, _jumped) = ((long)Math.Clamp(value.TotalSeconds * _info.Rate, 0, _length), true); }
    }

    /// <summary>The next sound, 30 times a second. Comes on a thread of the player, which waits for the handler.</summary>
    public event SoundHandler? Samples;

    /// <summary>It is at the end: with null, or with the reason if it stopped before. Comes on a thread of the player. Not raised by <see cref="Stop"/>.</summary>
    public event Action<Exception?>? Stopped;

    /// <summary>Goes on where it stopped, or at the beginning after the end.</summary>
    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null) return;
            lock (_file) if (_next >= _length) _next = 0;
            var stop = _stop = new();
            _thread = new Thread(() => Run(stop)) { IsBackground = true, Name = "Sound player" };
            _thread.Start();
        }
    }

    /// <summary>No sound comes after this.</summary>
    public void Stop()
    {
        Thread? thread;
        lock (_lock)
        {
            thread = _thread;
            _stop?.Cancel();
        }
        // Not from within a handler, where it would wait for itself.
        if (thread is not null && thread != Thread.CurrentThread) thread.Join();
    }

    private void Run(CancellationTokenSource stop)
    {
        Exception? error = null;
        try { Play(stop.Token); }
        catch (Exception e) { error = e; }
        bool asked = stop.IsCancellationRequested;
        lock (_lock) (_thread, _stop) = (null, null);
        if (!asked) Stopped?.Invoke(error);
    }

    private void Play(CancellationToken stop)
    {
        int block = Math.Max(1, _info.Rate / 30);
        var bytes = new byte[block * _info.Size];
        var samples = new float[block * _info.Channels];
        long clock = Stopwatch.GetTimestamp();
        double due = 0;                 // in seconds after it
        while (!stop.IsCancellationRequested)
        {
            if (_paused)
            {
                stop.WaitHandle.WaitOne(20);
                (clock, due) = (Stopwatch.GetTimestamp(), 0);
                continue;
            }
            int count;
            lock (_file)
            {
                if (_next >= _length)
                {
                    if (!Loop) return;
                    _next = 0;
                }
                count = (int)Math.Min(block, _length - _next);
                _file.Position = _info.Start + _next * _info.Size;
                _file.ReadExactly(bytes, 0, count * _info.Size);
                _next += count;
                _jumped = false;
            }
            var sound = samples.AsSpan(0, count * _info.Channels);
            Wav.ToFloat(bytes, _info, sound);

            double speed = Speed;
            if (speed > 0)
            {
                double early = due - Stopwatch.GetElapsedTime(clock).TotalSeconds;
                if (early > 0 && stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(early))) return;
                // After a long pause of the computer there is nothing to make up for.
                if (early < -1) (clock, due) = (Stopwatch.GetTimestamp(), 0);
                due += count / (_info.Rate * speed);
                // Moved while it waited: what it has is from the old place.
                lock (_file) if (_jumped) continue;
            }
            Samples?.Invoke(sound, _info.Rate, _info.Channels);
        }
    }

    public void Dispose()
    {
        lock (_lock) _disposed = true;
        Stop();
        _file.Dispose();
    }
}
