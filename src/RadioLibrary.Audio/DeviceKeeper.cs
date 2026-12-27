namespace RadioLibrary.Audio;

/// <summary>
/// Keeps one device open on a thread of its own: the one asked for, or the default of Windows. When it is unplugged, it
/// waits until the device is back.
/// </summary>
/// <param name="running">The state while the device is open.</param>
/// <param name="open">Opens a device, with the setup that was wanted. It calls the action when the device stops by itself.</param>
/// <param name="changed">The state, the error or the device is another.</param>
internal sealed class DeviceKeeper(string name, IDeviceList devices, TimeSpan interval, SoundState running,
    Func<string, object, Action<Exception?>, IDisposable> open, Action changed) : IDisposable
{
    private readonly object _lock = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;

    // Guarded by the lock: what is wanted.
    private bool _started, _disposed;
    private string? _deviceId;
    private object _setup = new();

    // Only on the thread: what there is.
    private IDisposable? _device;
    private string? _openId;
    private object? _openSetup;
    private volatile object? _failed, _current;

    public SoundState State { get; private set; }
    public string? Error { get; private set; }
    public string? OpenId { get; private set; }

    /// <summary>Whether <see cref="Start"/> was the last that was asked for.</summary>
    public bool IsStarted { get { lock (_lock) return _started; } }

    /// <summary>Also a moment before <see cref="State"/> tells it.</summary>
    public bool IsOpen => Volatile.Read(ref _device) is not null;

    public string? DeviceId
    {
        get { lock (_lock) return _deviceId; }
        set { lock (_lock) _deviceId = string.IsNullOrEmpty(value) ? null : value; _wake.Set(); }
    }

    /// <summary>What the device is opened with. Another object opens it again.</summary>
    public object Setup { set { lock (_lock) _setup = value; _wake.Set(); } }

    public void Start(object owner)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, owner);
            if (_started) return;
            _started = true;
            if (_thread is null)
            {
                _thread = new(Run) { IsBackground = true, Name = name };
                _thread.Start();
            }
        }
        _wake.Set();
    }

    public void Stop()
    {
        lock (_lock) _started = false;
        _wake.Set();
    }

    private void Run()
    {
        while (true)
        {
            bool started, disposed;
            string? wanted;
            object setup;
            lock (_lock) (started, disposed, wanted, setup) = (_started && !_disposed, _disposed, _deviceId, _setup);
            try { Update(started, wanted, setup); }
            catch (Exception e)
            {
                Close();
                Tell(SoundState.Waiting, e.Message, null);
            }
            if (disposed) return;
            if (started) _wake.WaitOne(interval);
            else _wake.WaitOne();
        }
    }

    private void Update(bool started, string? wanted, object setup)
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
        string? id = wanted ?? devices.DefaultId();
        if (_device is not null && id == _openId && setup == _openSetup) return;

        Close();
        if (id is null || !devices.Exists(id))
        {
            Tell(SoundState.Waiting, id is null ? "There is no sound device." : "The sound device is not there.", null);
            return;
        }
        if (error is not null) Tell(SoundState.Waiting, error, null);
        // A device that fails after it was replaced must not stop the new one.
        var current = new object();
        _current = current;
        Volatile.Write(ref _device, open(id, setup, e => { if (_current == current) { _failed = (object?)e ?? current; _wake.Set(); } }));
        (_openId, _openSetup) = (id, setup);
        Tell(running, null, id);
    }

    private void Close()
    {
        _current = null;
        _failed = null;
        var device = _device;
        Volatile.Write(ref _device, null);
        (_openId, _openSetup) = (null, null);
        device?.Dispose();
    }

    private void Tell(SoundState state, string? error, string? device)
    {
        if (State == state && Error == error && OpenId == device) return;
        (State, Error, OpenId) = (state, error, device);
        try { changed(); }
        // The sound goes on, whatever a listener does.
        catch (Exception e) { System.Diagnostics.Trace.TraceError("RadioLibrary.Audio: " + e); }
    }

    public void Dispose() => Dispose(true);

    /// <param name="wait">Until the device is closed. Not from its own thread, which would wait for itself.</param>
    public void Dispose(bool wait)
    {
        Thread? thread;
        lock (_lock)
        {
            if (_disposed) return;
            (_disposed, _started) = (true, false);
            thread = _thread;
        }
        _wake.Set();
        // Not from within a listener to the state either.
        if (wait && thread is not null && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(3));
    }
}
