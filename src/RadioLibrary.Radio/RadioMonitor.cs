using RadioLibrary.Dsp;

namespace RadioLibrary.Radio;

/// <summary>What a radio does now.</summary>
/// <param name="Frequency">In Hz.</param>
/// <param name="Mode">Null if this library does not have it.</param>
public sealed record RadioState(double Frequency, DemodMode? Mode, bool IsTransmitting);

/// <summary>
/// Keeps a display and a radio together: tells when somebody turns the knob of the radio, takes changes without waiting for
/// them, and connects again when the connection was lost.
/// </summary>
/// <param name="radio">Connected or not. It is not disposed here.</param>
/// <param name="interval">Between two looks at the radio. 200 ms if not given.</param>
public sealed class RadioMonitor(RadioControl radio, TimeSpan? interval = null) : IAsyncDisposable
{
    private readonly object _lock = new();
    private readonly TimeSpan _interval = interval ?? TimeSpan.FromMilliseconds(200);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _stop;
    private Task? _task;
    private double? _frequency;
    private DemodMode? _mode;
    private bool? _ptt;
    private RadioState? _state;
    private string? _problem;

    /// <summary>How long it waits before it connects again.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The radio has changed. Comes on another thread, and not with a value from before a change made here.</summary>
    public event Action<RadioState>? Changed;

    /// <summary><see cref="Problem"/> has changed, on another thread.</summary>
    public event Action? ProblemChanged;

    /// <summary>The last known, or null while there is no connection.</summary>
    public RadioState? State { get { lock (_lock) return _state; } }

    /// <summary>For the user: why there is no connection, or what the radio refuses. Null if all is well.</summary>
    public string? Problem { get { lock (_lock) return _problem; } }

    /// <summary>Tunes as soon as possible. Of many in a row, only the last matters.</summary>
    public void Tune(double frequency)
    {
        if (!(frequency is > 0 and < 1e12)) throw new ArgumentOutOfRangeException(nameof(frequency));
        lock (_lock) _frequency = frequency;
        Wake();
    }

    public void SetMode(DemodMode mode)
    {
        lock (_lock) _mode = mode;
        Wake();
    }

    /// <summary>Transmits, or stops that. Forgotten if there is no connection, so that nothing is sent much later.</summary>
    public void SetPtt(bool transmit)
    {
        lock (_lock) _ptt = transmit;
        Wake();
    }

    private void Wake()
    {
        lock (_wake) if (_wake.CurrentCount == 0) _wake.Release();
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_task is { IsCompleted: false }) return;
            _stop?.Dispose();
            var stop = _stop = new CancellationTokenSource();
            _task = Task.Run(() => Run(stop.Token));
        }
    }

    /// <summary>Stops and disconnects the radio, which then does not transmit any more.</summary>
    public async Task StopAsync()
    {
        Task? task;
        lock (_lock)
        {
            task = _task;
            _stop?.Cancel();
        }
        if (task is not null) await task.ConfigureAwait(false);
    }

    private async Task Run(CancellationToken stop)
    {
        int silent = 0;
        try
        {
            while (true)
                try
                {
                    if (!radio.IsConnected)
                    {
                        lock (_lock) (_ptt, _state) = (null, null);
                        await radio.ConnectAsync(stop).ConfigureAwait(false);
                        SetProblem(null);
                    }
                    await Step(stop).ConfigureAwait(false);
                    silent = 0;
                    await _wake.WaitAsync(_interval, stop).ConfigureAwait(false);
                }
                catch (TimeoutException e)
                {
                    // Once is nothing.
                    if (++silent < 3)
                    {
                        await Task.Delay(_interval, stop).ConfigureAwait(false);
                        continue;
                    }
                    silent = 0;
                    SetProblem(e.Message);
                    await radio.DisconnectAsync().ConfigureAwait(false);
                    await Task.Delay(RetryDelay, stop).ConfigureAwait(false);
                }
                catch (RadioRefusedException e)
                {
                    SetProblem(e.Message);
                    await Task.Delay(_interval, stop).ConfigureAwait(false);
                }
                catch (RadioException e)
                {
                    lock (_lock) (_ptt, _state) = (null, null);
                    SetProblem(e.Message);
                    if (!e.CanRetry) return;
                    await Task.Delay(RetryDelay, stop).ConfigureAwait(false);
                }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_lock) (_ptt, _state) = (null, null);
            await radio.DisconnectAsync().ConfigureAwait(false);
        }
    }

    private async Task Step(CancellationToken stop)
    {
        double? frequency;
        DemodMode? mode;
        bool? ptt;
        lock (_lock)
        {
            (frequency, mode, ptt) = (_frequency, _mode, _ptt);
            // The rest waits for the next time if there is no answer. But the radio never begins to transmit late.
            if (_ptt == true) _ptt = null;
        }
        bool wrote = frequency is not null || mode is not null || ptt is not null;
        // To stop comes before all else, to begin after it.
        if (ptt == false) await Do(radio.SetPttAsync(false, stop), () => { if (_ptt == false) _ptt = null; }).ConfigureAwait(false);
        if (mode is { } m) await Do(radio.SetModeAsync(m, stop), () => { if (_mode == m) _mode = null; }).ConfigureAwait(false);
        if (frequency is { } f) await Do(radio.SetFrequencyAsync(f, stop), () => { if (_frequency == f) _frequency = null; }).ConfigureAwait(false);
        if (ptt == true) await radio.SetPttAsync(true, stop).ConfigureAwait(false);
        if (wrote) SetProblem(null);

        var now = new RadioState(await radio.GetFrequencyAsync(stop).ConfigureAwait(false), await radio.GetModeAsync(stop).ConfigureAwait(false),
            await radio.GetPttAsync(stop).ConfigureAwait(false));
        lock (_lock)
        {
            // Older than what the user wants by now
            if (_frequency is not null || _mode is not null || _ptt is not null || now == _state) return;
            _state = now;
        }
        Changed?.Invoke(now);
    }

    /// <param name="done">Forgets the wish, also when the radio has refused it.</param>
    private async Task Do(Task wish, Action done)
    {
        try { await wish.ConfigureAwait(false); }
        catch (RadioRefusedException) { lock (_lock) done(); throw; }
        lock (_lock) done();
    }

    private void SetProblem(string? problem)
    {
        lock (_lock)
        {
            if (_problem == problem) return;
            _problem = problem;
        }
        ProblemChanged?.Invoke();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
