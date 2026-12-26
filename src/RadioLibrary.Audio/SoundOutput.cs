namespace RadioLibrary.Audio;

public enum SoundState
{
    Stopped,
    /// <summary>There is no device, or it cannot be opened. It is tried again every second.</summary>
    Waiting,
    Playing,
}

/// <summary>
/// Plays sound on a device of Windows. Call <see cref="Write"/> with what the receiver gives, from any thread.
/// </summary>
/// <remarks>
/// When the device is unplugged it waits, and goes on when the device is back. Without a <see cref="DeviceId"/> it follows
/// the default device of Windows. Nothing here throws because of a device: see <see cref="State"/> and <see cref="Error"/>.
/// </remarks>
public sealed class SoundOutput : IDisposable
{
    private readonly ISoundDevices _devices;
    private readonly int _latency;
    private readonly TimeSpan _interval;
    private readonly object _lock = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private bool _started, _disposed;

    // Guarded by the lock: what is wanted.
    private string? _deviceId;
    private int _rate = 48000;
    private SoundBuffer _buffer;
    private double _volume = 1;
    private bool _muted;

    // Only on the thread: what there is.
    private IDisposable? _playing;
    private string? _playingId;
    private SoundBuffer? _playingBuffer;
    private volatile object? _failed;

    /// <param name="latency">In milliseconds, how much sound waits to be played. Less breaks off more easily.</param>
    public SoundOutput(int latency = 120) : this(new WindowsDevices(), latency, TimeSpan.FromSeconds(1)) { }

    internal SoundOutput(ISoundDevices devices, int latency, TimeSpan interval)
    {
        if (latency is < 20 or > 5000) throw new ArgumentOutOfRangeException(nameof(latency), "20 to 5000 ms.");
        (_devices, _latency, _interval) = (devices, latency, interval);
        _buffer = NewBuffer();
    }

    /// <summary>The devices that are plugged in.</summary>
    public static IReadOnlyList<SoundDevice> Devices() => new WindowsDevices().List();

    /// <summary><see cref="State"/>, <see cref="Error"/> or the device has changed. Comes on another thread.</summary>
    public event EventHandler? StateChanged;

    public SoundState State { get; private set; }

    /// <summary>Why it is <see cref="SoundState.Waiting"/>, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>The device it plays on now, or null.</summary>
    public string? PlayingOn { get; private set; }

    /// <summary>From <see cref="Devices"/>. Null follows the default device of Windows. It never plays on another than the one asked for.</summary>
    public string? DeviceId
    {
        get { lock (_lock) return _deviceId; }
        set { lock (_lock) _deviceId = string.IsNullOrEmpty(value) ? null : value; _wake.Set(); }
    }

    /// <summary>From 0 to 1. It sounds more even if a slider gives its square.</summary>
    public double Volume
    {
        get { lock (_lock) return _volume; }
        set
        {
            if (!(value is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(value), "0 to 1.");
            lock (_lock) { _volume = value; SetVolume(); }
        }
    }

    public bool IsMuted
    {
        get { lock (_lock) return _muted; }
        set { lock (_lock) { _muted = value; SetVolume(); } }
    }

    /// <summary>In milliseconds, how much sound waits to be played.</summary>
    public double Buffered { get { lock (_lock) return _buffer.Waiting * 1000 / _rate; } }

    /// <summary>How often the sound broke off since the rate last changed, because too little came.</summary>
    public long Gaps { get { lock (_lock) return _buffer.Gaps; } }

    private void SetVolume() => _buffer.Volume = _muted ? 0 : (float)_volume;

    private SoundBuffer NewBuffer() => new((int)((long)_rate * _latency / 1000)) { Volume = _muted ? 0 : (float)_volume };

    /// <summary>Begins to play. The device is opened on another thread.</summary>
    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;
            _started = true;
            if (_thread is null)
            {
                _thread = new(Run) { IsBackground = true, Name = "Sound output" };
                _thread.Start();
            }
        }
        _wake.Set();
    }

    /// <summary>Lets go of the device. What is written meanwhile is not kept.</summary>
    public void Stop()
    {
        lock (_lock) { _started = false; _buffer.Clear(); }
        _wake.Set();
    }

    /// <summary>Plays sound after what was written before. It never waits: what is too much is thrown away.</summary>
    /// <param name="samples">-1 to 1, the channels taking turns. Of more than two, the first two are played.</param>
    /// <param name="sampleRate">Any that the device can convert, 8000 to 192000. A change opens the device again.</param>
    public void Write(ReadOnlySpan<float> samples, int sampleRate, int channels = 1)
    {
        if (sampleRate is < 1000 or > 768000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(channels));
        lock (_lock)
        {
            if (!_started) return;
            if (sampleRate != _rate)
            {
                _rate = sampleRate;
                _buffer = NewBuffer();
                _wake.Set();
            }
            // Without a device nobody reads. Old sound must not come out later.
            if (State == SoundState.Playing || _playing is not null) _buffer.Write(samples, channels);
        }
    }

    // ── The thread that opens and closes ──

    private void Run()
    {
        while (true)
        {
            bool started, disposed;
            string? wanted;
            int rate;
            SoundBuffer buffer;
            lock (_lock) (started, disposed, wanted, rate, buffer) = (_started && !_disposed, _disposed, _deviceId, _rate, _buffer);
            try { Update(started, wanted, rate, buffer); }
            catch (Exception e)
            {
                Close();
                Tell(SoundState.Waiting, e.Message, null);
            }
            if (disposed) return;
            if (started) _wake.WaitOne(_interval);
            else _wake.WaitOne();
        }
    }

    private void Update(bool started, string? wanted, int rate, SoundBuffer buffer)
    {
        if (!started)
        {
            Close();
            Tell(SoundState.Stopped, null, null);
            return;
        }

        string? error = null;
        if (_failed is { } failed)
        {
            error = (failed as Exception)?.Message ?? "The device has stopped.";
            Close();
        }
        string? id = wanted ?? _devices.DefaultId();
        if (_playing is not null && id == _playingId && buffer == _playingBuffer) return;

        Close();
        if (id is null || !_devices.Exists(id))
        {
            Tell(SoundState.Waiting, id is null ? "There is no sound device." : "The sound device is not there.", null);
            return;
        }
        if (error is not null) Tell(SoundState.Waiting, error, null);
        buffer.Clear();
        // A device that fails after it was replaced must not stop the new one.
        var current = new object();
        _current = current;
        _playing = _devices.Play(id, rate, buffer, e => { if (_current == current) { _failed = (object?)e ?? current; _wake.Set(); } });
        (_playingId, _playingBuffer) = (id, buffer);
        Tell(SoundState.Playing, null, id);
    }

    private volatile object? _current;

    private void Close()
    {
        _current = null;
        _failed = null;
        var playing = _playing;
        (_playing, _playingId, _playingBuffer) = (null, null, null);
        playing?.Dispose();
    }

    private void Tell(SoundState state, string? error, string? device)
    {
        if (State == state && Error == error && PlayingOn == device) return;
        (State, Error, PlayingOn) = (state, error, device);
        try { StateChanged?.Invoke(this, EventArgs.Empty); }
        // The sound goes on, whatever a listener does.
        catch (Exception e) { System.Diagnostics.Trace.TraceError("RadioLibrary.Audio: " + e); }
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_lock)
        {
            if (_disposed) return;
            (_disposed, _started) = (true, false);
            thread = _thread;
        }
        _wake.Set();
        // Not from within StateChanged, where it would wait for itself.
        if (thread is not null && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(3));
    }
}
