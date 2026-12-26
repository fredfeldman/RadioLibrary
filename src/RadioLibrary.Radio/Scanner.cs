using RadioLibrary.Dsp;

namespace RadioLibrary.Radio;

/// <summary>When a <see cref="Scanner"/> goes on from a station.</summary>
public enum ScanResume
{
    /// <summary>When the station has been silent for <see cref="Scanner.HangTime"/>.</summary>
    WhenSilent,
    /// <summary>After <see cref="Scanner.ListenTime"/>, or when it is silent before that.</summary>
    AfterTime,
    /// <summary>Only with <see cref="Scanner.Next"/>.</summary>
    Never,
}

/// <summary>Goes from one memory or frequency to the next, and stays where something is heard.</summary>
/// <remarks>
/// It knows nothing of the radio. Tune it when <see cref="Tune"/> tells, and call <see cref="Update"/> about 20 times a second
/// with <see cref="Receiver.SquelchOpen"/>. A squelch must be set. Use it from one thread.
/// </remarks>
/// <param name="time">Another clock, for tests.</param>
public sealed class Scanner(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly HashSet<double> _lockedOut = [];
    private IReadOnlyList<Memory> _places = [];
    private int _at = -1;
    private long _tuned, _stopped, _heard;

    /// <summary>Where to look. Those with <see cref="Memory.Skip"/> are left out.</summary>
    public IReadOnlyList<Memory> Places
    {
        get => _places;
        set
        {
            _places = value ?? throw new ArgumentNullException(nameof(value));
            _at = -1;
            if (!IsRunning) return;
            Stop();
            Start();
        }
    }

    /// <summary>All frequencies from one to another.</summary>
    /// <param name="start">In Hz.</param>
    /// <param name="stop">In Hz.</param>
    /// <param name="step">In Hz.</param>
    public static IReadOnlyList<Memory> Range(double start, double stop, double step, DemodMode mode = DemodMode.Nfm)
    {
        if (!(step >= 1) || !(stop >= start) || !((stop - start) / step <= 1e6)) throw new ArgumentOutOfRangeException(nameof(step), "That is no range, or it has more than a million steps.");
        return [.. Enumerable.Range(0, (int)((stop - start) / step + 1e-6) + 1).Select(n => new Memory { Frequency = start + n * step, Mode = mode })];
    }

    /// <summary>How long it waits after tuning before it believes the squelch: until new samples have come through the receiver.</summary>
    public TimeSpan SettleTime { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>The same for a memory with <see cref="Memory.ToneSquelch"/>, as it takes a while to tell one tone from another.</summary>
    public TimeSpan ToneSettleTime { get; set; } = TimeSpan.FromMilliseconds(700);

    public ScanResume Resume { get; set; } = ScanResume.WhenSilent;

    /// <summary>How long it waits for an answer when a station falls silent.</summary>
    public TimeSpan HangTime { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>With <see cref="ScanResume.AfterTime"/>.</summary>
    public TimeSpan ListenTime { get; set; } = TimeSpan.FromSeconds(5);

    public bool IsRunning { get; private set; }

    /// <summary>It has found something and stays there.</summary>
    public bool IsStopped { get; private set; }

    /// <summary>Where it is, or null before the start.</summary>
    public Memory? Current => _at < 0 ? null : _places[_at];

    /// <summary>Left out until <see cref="ClearLockouts"/>, by frequency.</summary>
    public IReadOnlyCollection<double> LockedOut => _lockedOut;

    /// <summary>Tune the radio to this now.</summary>
    public event Action<Memory>? Tune;

    /// <summary>Something is heard here.</summary>
    public event Action<Memory>? Found;

    /// <summary>Begins where it was. There is nothing to do if all places are left out.</summary>
    public void Start()
    {
        if (IsRunning) return;
        IsRunning = true;
        Move();
    }

    /// <summary>Stays where it is.</summary>
    public void Stop() => (IsRunning, IsStopped) = (false, false);

    /// <summary>Goes on from a station.</summary>
    public void Next()
    {
        if (IsRunning) Move();
    }

    /// <summary>Goes on, and does not come back here: a carrier that is always there.</summary>
    public void LockOut()
    {
        if (Current is not { } place) return;
        _lockedOut.Add(place.Frequency);
        Next();
    }

    public void ClearLockouts() => _lockedOut.Clear();

    /// <param name="open">Whether something is heard now.</param>
    public void Update(bool open)
    {
        if (!IsRunning) return;
        if (_at < 0) { Move(); return; }
        long now = _time.GetTimestamp();
        if (IsStopped)
        {
            if (open) _heard = now;
            bool silent = _time.GetElapsedTime(_heard, now) >= HangTime, enough = _time.GetElapsedTime(_stopped, now) >= ListenTime;
            if (Resume != ScanResume.Never && silent || Resume == ScanResume.AfterTime && enough) Move();
            return;
        }
        var place = _places[_at];
        if (_time.GetElapsedTime(_tuned, now) < (place.ToneSquelch is null ? SettleTime : ToneSettleTime)) return;
        if (!open) { Move(); return; }
        (IsStopped, _stopped, _heard) = (true, now, now);
        Found?.Invoke(place);
    }

    private void Move()
    {
        IsStopped = false;
        for (int n = 0; n < _places.Count; n++)
        {
            _at = (_at + 1) % _places.Count;
            var place = _places[_at];
            if (place.Skip || _lockedOut.Contains(place.Frequency)) continue;
            _tuned = _time.GetTimestamp();
            Tune?.Invoke(place);
            return;
        }
        // All are left out.
        _at = -1;
    }
}
