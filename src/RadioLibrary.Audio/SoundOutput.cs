namespace RadioLibrary.Audio;

public enum SoundState
{
    Stopped,
    /// <summary>There is no device, or it cannot be opened. It is tried again every second.</summary>
    Waiting,
    /// <summary>With <see cref="SoundOutput"/>.</summary>
    Playing,
    /// <summary>With <see cref="SoundInput"/>.</summary>
    Listening,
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
    private readonly DeviceKeeper _keeper;
    private readonly int _latency;
    private readonly object _lock = new();

    // Guarded by the lock.
    private int _rate = 48000;
    private SoundBuffer _buffer;
    private double _volume = 1;
    private bool _muted;

    /// <param name="latency">In milliseconds, how much sound waits to be played. Less breaks off more easily.</param>
    public SoundOutput(int latency = 120) : this(new WindowsDevices(NAudio.CoreAudioApi.DataFlow.Render), latency, TimeSpan.FromSeconds(1)) { }

    internal SoundOutput(ISoundDevices devices, int latency, TimeSpan interval)
    {
        if (latency is < 20 or > 5000) throw new ArgumentOutOfRangeException(nameof(latency), "20 to 5000 ms.");
        _latency = latency;
        _buffer = NewBuffer();
        _keeper = new("Sound output", devices, interval, SoundState.Playing, (id, setup, failed) =>
        {
            var (rate, buffer) = (Sink)setup;
            buffer.Clear();
            return devices.Play(id, rate, buffer, failed);
        }, () => StateChanged?.Invoke(this, EventArgs.Empty)) { Setup = new Sink(_rate, _buffer) };
    }

    private sealed record Sink(int Rate, SoundBuffer Buffer);

    /// <summary>The devices that are plugged in.</summary>
    public static IReadOnlyList<SoundDevice> Devices() => new WindowsDevices(NAudio.CoreAudioApi.DataFlow.Render).List();

    /// <summary><see cref="State"/>, <see cref="Error"/> or the device has changed. Comes on another thread.</summary>
    public event EventHandler? StateChanged;

    public SoundState State => _keeper.State;

    /// <summary>Why it is <see cref="SoundState.Waiting"/>, or null.</summary>
    public string? Error => _keeper.Error;

    /// <summary>The device it plays on now, or null.</summary>
    public string? PlayingOn => _keeper.OpenId;

    /// <summary>From <see cref="Devices"/>. Null follows the default device of Windows. It never plays on another than the one asked for.</summary>
    public string? DeviceId { get => _keeper.DeviceId; set => _keeper.DeviceId = value; }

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
    public void Start() => _keeper.Start(this);

    /// <summary>Lets go of the device. What is written meanwhile is not kept.</summary>
    public void Stop()
    {
        _keeper.Stop();
        lock (_lock) _buffer.Clear();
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
            if (!_keeper.IsStarted) return;
            if (sampleRate != _rate)
            {
                _rate = sampleRate;
                _buffer = NewBuffer();
                _keeper.Setup = new Sink(_rate, _buffer);
            }
            // Without a device nobody reads. Old sound must not come out later.
            if (_keeper.IsOpen) _buffer.Write(samples, channels);
        }
    }

    public void Dispose() => _keeper.Dispose();
}
