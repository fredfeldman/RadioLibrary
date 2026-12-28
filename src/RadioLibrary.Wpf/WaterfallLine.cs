namespace RadioLibrary;

/// <summary>One spectrum of the past: its levels, and the frequencies and time they belong to.</summary>
internal sealed class WaterfallLine
{
    /// <summary>Lines keep at most this many bins; more are reduced by their peaks.</summary>
    private const int MaxBins = 8192;

    private short[] _levels = [];     // dB × 100

    public double Start { get; private set; }
    public double BinHz { get; private set; }
    /// <summary>UTC.</summary>
    public DateTime Time { get; private set; }

    /// <summary>In dB, the noise of the whole line.</summary>
    public float Floor { get; private set; }

    /// <summary>How uneven the noise is across the line, by <see cref="NoiseShape"/>. Empty if not known.</summary>
    public float[] Unevenness { get; set; } = [];

    /// <summary>In dB, how far the noise at a frequency is above that of the line.</summary>
    public float UnevennessAt(double hz) => NoiseShape.At(Unevenness, (hz - Start) / BinHz / Bins);

    public int Bins => _levels.Length;
    /// <summary>In dB.</summary>
    public float this[int bin] => _levels[bin] * 0.01f;

    /// <summary>One that stays when this one is used again.</summary>
    public WaterfallLine Copy() => new() { _levels = [.. _levels], Start = Start, BinHz = BinHz, Time = Time, Floor = Floor, Unevenness = Unevenness };

    /// <summary>The bins that a range of frequencies touches. Empty outside the line.</summary>
    public (int From, int To) Range(double startHz, double stopHz)
    {
        int from = (int)Math.Clamp(Math.Floor((startHz - Start) / BinHz), 0, Bins), to = (int)Math.Clamp(Math.Ceiling((stopHz - Start) / BinHz - 1e-9), 0, Bins);
        return (from, Math.Max(from, to));
    }

    public void Store(ReadOnlySpan<float> levels, double start, double binHz, DateTime time)
    {
        // Groups of the same size, so that each kept bin still has one width.
        int group = (levels.Length + MaxBins - 1) / MaxBins, bins = (levels.Length + group - 1) / group;
        if (_levels.Length != bins) _levels = new short[bins];
        for (int i = 0; i < bins; i++)
            _levels[i] = (short)(SpectrumMath.Reduce(levels[(i * group)..Math.Min((i + 1) * group, levels.Length)], Detector.Peak) * 100);
        (Start, BinHz, Time, Floor, Unevenness) = (start, binHz * group, time, SpectrumMath.NoiseFloor(levels), []);
    }

    /// <summary>In dB. Null outside the line.</summary>
    public double? LevelAt(double hz)
    {
        double bin = Math.Floor((hz - Start) / BinHz);
        return bin >= 0 && bin < _levels.Length ? _levels[(int)bin] / 100.0 : null;
    }

    /// <summary>Adds the noise of this line to what is known of it.</summary>
    public void AddTo(NoiseShape noise, double seconds, ref float[] scratch)
    {
        if (scratch.Length < Bins) scratch = new float[Bins];
        for (int i = 0; i < Bins; i++) scratch[i] = this[i];
        noise.Add(scratch.AsSpan(0, Bins), seconds);
    }

    /// <summary>One level per column of the view; -infinity where there is no data.</summary>
    /// <param name="flatten">Takes <see cref="Unevenness"/> away.</param>
    /// <param name="scratch">Room to work in, kept by the caller from line to line.</param>
    public void Project(double viewStart, double viewSpan, Span<float> columns, Detector detector, bool interpolate, bool fillTop, bool flatten, ref float[] scratch)
    {
        // Only the bins in view, and two beside them for the slopes.
        int from = (int)Math.Clamp((viewStart - Start) / BinHz - 2, 0, _levels.Length);
        int to = (int)Math.Clamp((viewStart + viewSpan - Start) / BinHz + 3, from, _levels.Length);
        var levels = _levels.AsSpan(from, to - from);
        if (scratch.Length < levels.Length) scratch = new float[levels.Length];
        for (int i = 0; i < levels.Length; i++) scratch[i] = levels[i] * 0.01f;
        if (flatten && Unevenness.Length > 0)
            for (int i = 0; i < levels.Length; i++) scratch[i] -= NoiseShape.At(Unevenness, (from + i + 0.5) / _levels.Length);
        SpectrumMath.Project(scratch.AsSpan(0, levels.Length), Start + from * BinHz, BinHz, viewStart, viewSpan, columns, detector, interpolate, fillTop && to == _levels.Length);
    }
}

/// <summary>Joins spectra to lines, so that a waterfall moves at a speed of its own.</summary>
internal sealed class LineJoiner
{
    private float[] _joined = [];
    private int _count;
    private double _start, _binHz;
    private DateTime _due = DateTime.MinValue;

    public void Reset() => (_count, _due) = (0, DateTime.MinValue);

    /// <summary>Takes one spectrum. True if it completes a line.</summary>
    /// <param name="linesPerSecond">0 makes a line of every spectrum.</param>
    public bool Add(ReadOnlySpan<float> levels, double start, double binHz, DateTime time, double linesPerSecond, Detector detector, out ReadOnlySpan<float> line)
    {
        line = levels;
        if (linesPerSecond <= 0)
        {
            _count = 0;
            return true;
        }

        if (_joined.Length != levels.Length || _start != start || _binHz != binHz) _count = 0;
        if (_joined.Length != levels.Length) _joined = new float[levels.Length];
        (_start, _binHz) = (start, binHz);
        if (_count == 0 || detector == Detector.Sample) levels.CopyTo(_joined);
        else
        {
            for (int i = 0; i < _joined.Length; i++)
            {
                _joined[i] = detector switch
                {
                    Detector.Peak => Math.Max(_joined[i], levels[i]),
                    Detector.Minimum => Math.Min(_joined[i], levels[i]),
                    _ => _joined[i] + (levels[i] - _joined[i]) / (_count + 1),
                };
            }
        }
        _count++;

        var interval = TimeSpan.FromSeconds(1 / linesPerSecond);
        // A recording started again goes back in time: then nothing is due any more.
        if (time < _due && _due - time <= interval) return false;
        // From when it was due, so that the speed is right on average; from now after a pause.
        _due = time - _due < interval && time >= _due ? _due + interval : time + interval;
        _count = 0;
        line = _joined;
        return true;
    }
}
