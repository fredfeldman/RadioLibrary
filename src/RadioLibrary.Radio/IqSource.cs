namespace RadioLibrary.Radio;

/// <summary>Takes a block of samples. It is valid until the handler returns.</summary>
/// <param name="iq">I and Q in turn, -1 to 1.</param>
/// <param name="centerFrequency">In Hz.</param>
/// <param name="sampleRate">In Hz, what the radio really gives.</param>
public delegate void IqHandler(ReadOnlySpan<float> iq, double centerFrequency, int sampleRate);

/// <summary>A radio cannot be opened, or has stopped. The message is for the user.</summary>
public class RadioException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>False if nothing will change until the user does something, such as correcting the password.</summary>
    public bool CanRetry { get; init; } = true;
}

/// <summary>Something that gives IQ samples: a radio, or a recording.</summary>
public abstract class IqSource : IDisposable
{
    private readonly object _lock = new();
    private Thread? _thread;
    private CancellationTokenSource? _stop;

    /// <summary>For the user.</summary>
    public abstract string Name { get; }

    /// <summary>In Hz. Set it before <see cref="Start"/>; the radio may choose one near it, and then this tells which.</summary>
    public abstract int SampleRate { get; set; }

    /// <summary>In Hz. It may be set at any time, unless <see cref="CanTune"/> is false.</summary>
    public abstract double CenterFrequency { get; set; }

    /// <summary>False for a recording.</summary>
    public virtual bool CanTune => true;

    public bool IsRunning { get { lock (_lock) return _thread is not null; } }

    /// <summary>New samples. Comes on a thread of the source, which waits for the handler: be quick, or samples get lost.</summary>
    public event IqHandler? Samples;

    /// <summary>
    /// It has stopped by itself: with the reason, or with null at the end of a recording. Comes on a thread of the source,
    /// after which it can be started again. Not raised by <see cref="Stop"/>.
    /// </summary>
    public event Action<Exception?>? Stopped;

    /// <summary>Opens the radio and begins. It may take some seconds.</summary>
    /// <exception cref="RadioException">It cannot be opened.</exception>
    public void Start()
    {
        lock (_lock)
        {
            if (_thread is not null) return;
            var stop = new CancellationTokenSource();
            try { Open(stop.Token); }
            catch
            {
                Close();
                throw;
            }
            _stop = stop;
            _thread = new Thread(() => Run(stop)) { IsBackground = true, Name = GetType().Name, Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    /// <summary>Stops and lets go of the radio. No samples come after this.</summary>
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
        try { while (!stop.IsCancellationRequested && Read(stop.Token)) { } }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) { error = e; }

        try { Close(); }
        // It is gone already.
        catch (Exception e) { error ??= e; }
        bool asked = stop.IsCancellationRequested;
        lock (_lock) (_thread, _stop) = (null, null);
        if (!asked) Stopped?.Invoke(error);
    }

    private protected void Emit(ReadOnlySpan<float> iq, double centerFrequency, int sampleRate) => Samples?.Invoke(iq, centerFrequency, sampleRate);

    private protected abstract void Open(CancellationToken stop);
    /// <summary>Waits for samples and emits them.</summary>
    /// <returns>False when there are no more.</returns>
    private protected abstract bool Read(CancellationToken stop);
    /// <summary>Also after an <see cref="Open"/> that came half way.</summary>
    private protected abstract void Close();

    public virtual void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }
}
