using System.Diagnostics;

namespace RadioLibrary.Audio;

/// <summary>Which channels of a device are wanted. Some radios have their two receivers on the left and the right.</summary>
public enum SoundChannel
{
    /// <summary>One channel, of both together.</summary>
    Mix,
    /// <summary>One channel.</summary>
    Left,
    /// <summary>One channel.</summary>
    Right,
    /// <summary>Two channels, also from a device that has only one.</summary>
    Both,
}

/// <summary>
/// Takes sound from a device of Windows: a sound card, the USB port of a radio, or a virtual cable. For decoders and
/// displays without an SDR.
/// </summary>
/// <remarks>
/// When the device is unplugged it waits, and goes on when the device is back. Without a <see cref="DeviceId"/> it follows
/// the default device of Windows. Nothing here throws because of a device: see <see cref="State"/> and <see cref="Error"/>.
/// </remarks>
public sealed class SoundInput : IDisposable
{
    private readonly DeviceKeeper _keeper;
    private float[] _picked = [];
    private volatile SoundChannel _channel;
    private volatile float _peak;
    /// <summary>When the last sound came, or when the device was opened.</summary>
    private long _lastTaken;
    /// <summary>The thread that is in a handler now, or 0.</summary>
    private volatile int _handling;

    /// <param name="sampleRate">In Hz, what you want. Windows converts from that of the device.</param>
    public SoundInput(int sampleRate = 48000) : this(new WindowsDevices(NAudio.CoreAudioApi.DataFlow.Capture), sampleRate, TimeSpan.FromSeconds(1)) { }

    internal SoundInput(ISoundInputs devices, int sampleRate, TimeSpan interval)
    {
        if (sampleRate is < 8000 or > 192000) throw new ArgumentOutOfRangeException(nameof(sampleRate), "8000 to 192000 Hz.");
        SampleRate = sampleRate;
        _keeper = new("Sound input", devices, interval, SoundState.Listening, (id, _, failed) =>
        {
            _peak = 0;
            Volatile.Write(ref _lastTaken, Stopwatch.GetTimestamp());
            return devices.Listen(id, sampleRate, Take, failed);
        }, () => StateChanged?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>The devices with sound to take that are plugged in.</summary>
    public static IReadOnlyList<SoundDevice> Devices() => new WindowsDevices(NAudio.CoreAudioApi.DataFlow.Capture).List();

    /// <summary>
    /// New sound, as it comes, some 100 times a second. Comes on a thread of the device, which waits for the handler: be
    /// quick, or sound gets lost.
    /// </summary>
    public event SoundHandler? Samples;

    /// <summary><see cref="State"/>, <see cref="Error"/> or the device has changed. Comes on another thread.</summary>
    public event EventHandler? StateChanged;

    public int SampleRate { get; }

    public SoundState State => _keeper.State;

    /// <summary>
    /// Why it is <see cref="SoundState.Waiting"/>, or null. Also while it is <see cref="SoundState.Listening"/>, if nothing came for
    /// three seconds, not even silence: then Windows or the driver is stuck. That raises no <see cref="StateChanged"/>.
    /// </summary>
    public string? Error => _keeper.Error ?? (State == SoundState.Listening && Stopwatch.GetElapsedTime(Volatile.Read(ref _lastTaken)) > Patience ? "The device is open, but no sound comes from it." : null);

    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The device it takes sound from now, or null.</summary>
    public string? ListeningTo => _keeper.OpenId;

    /// <summary>From <see cref="Devices"/>. Null follows the default device of Windows. It never listens to another than the one asked for.</summary>
    public string? DeviceId { get => _keeper.DeviceId; set => _keeper.DeviceId = value; }

    /// <summary>Change it at any time.</summary>
    public SoundChannel Channel { get => _channel; set => _channel = value; }

    /// <summary>In dB, the loudest of late, for a meter. 0 is as loud as can be: there it is cut off already, so turn it down before.</summary>
    public double Level => State == SoundState.Listening ? 20 * Math.Log10(_peak + 1e-10) : -200;

    /// <summary>Begins to listen. The device is opened on another thread.</summary>
    public void Start() => _keeper.Start(this);

    /// <summary>Lets go of the device. One more block may be on its way.</summary>
    public void Stop() => _keeper.Stop();

    private void Take(ReadOnlySpan<float> samples, int channels)
    {
        if (!_keeper.IsStarted || samples.IsEmpty) return;
        Volatile.Write(ref _lastTaken, Stopwatch.GetTimestamp());
        var channel = _channel;
        int made = channel == SoundChannel.Both ? 2 : 1, frames = samples.Length / channels;
        if (_picked.Length < frames * made) _picked = new float[frames * made];
        // The meter falls by 20 dB a second.
        float peak = _peak * MathF.Pow(10, -(float)frames / SampleRate);
        for (int n = 0; n < frames; n++)
        {
            float left = samples[n * channels], right = channels > 1 ? samples[n * channels + 1] : left;
            peak = Math.Max(peak, channel switch
            {
                SoundChannel.Left => Math.Abs(left), SoundChannel.Right => Math.Abs(right), _ => Math.Max(Math.Abs(left), Math.Abs(right)),
            });
            if (made == 2) (_picked[2 * n], _picked[2 * n + 1]) = (left, right);
            else _picked[n] = channel switch { SoundChannel.Left => left, SoundChannel.Right => right, _ => (left + right) / 2 };
        }
        _peak = peak;
        _handling = Environment.CurrentManagedThreadId;
        try { Samples?.Invoke(_picked.AsSpan(0, frames * made), SampleRate, made); }
        // The device is not to blame, and opening it again would not help.
        catch (Exception e) { Trace.TraceError("RadioLibrary.Audio: " + e); }
        finally { _handling = 0; }
    }

    // From within a handler, the device cannot be waited for: it waits for the handler.
    public void Dispose() => _keeper.Dispose(_handling != Environment.CurrentManagedThreadId);
}
