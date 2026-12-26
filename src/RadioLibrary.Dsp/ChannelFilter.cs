namespace RadioLibrary.Dsp;

/// <summary>
/// The filter around the tuned frequency. It can be changed while signals run through it: for 5 ms both the old and
/// the new one are heard, one fading into the other.
/// </summary>
/// <remarks>
/// A narrower filter looks at more samples, and so would come later. Old and new must fit together, so all filters wait
/// as long as one a third as wide would need. Only one narrower than that makes the wait longer.
/// </remarks>
internal sealed class ChannelFilter
{
    private const double Attenuation = 70, Sharpest = 60;

    private readonly double _rate, _slope;
    private readonly int _past, _fadeLength;
    private Taps _now = Taps.Silent;
    private Taps? _next;
    private int _wait, _faded, _count;
    private float[] _i, _q;

    /// <param name="slope">How long the edge of the filter is, as a part of its width.</param>
    public ChannelFilter(double rate, double slope)
    {
        (_rate, _slope) = (rate, slope);
        _past = 2 * Half(Sharpest);
        _fadeLength = Math.Max(1, (int)(0.005 * rate));
        _i = new float[_past + 4096];
        _q = new float[_past + 4096];
        _count = _past;
    }

    /// <summary>Whether one filter fades into another now. Until that is done, there can be no third.</summary>
    public bool IsBusy => _next is not null;

    /// <summary>How many samples it takes until the filter has seen enough to be right.</summary>
    public int Length => _wait + _now.Half;

    /// <summary>For how many samples a short pulse is heard.</summary>
    public int Ringing => 2 * _now.Half;

    /// <summary>In Hz, from where to where to let through. Nothing at all if the end is not above the beginning.</summary>
    /// <param name="atOnce">Without fading, for a filter that nothing went through yet.</param>
    public void Set(double low, double high, bool atOnce = false)
    {
        var taps = high - low < 1 ? Taps.Silent : Design(low, high);
        if (taps.Half > _wait) _wait = Math.Max(taps.Half, Half(Edge(high - low) / 3));
        if (atOnce) (_now, _next) = (taps with { Wait = _wait }, null);
        else (_next, _faded) = (taps with { Wait = _wait }, 0);
    }

    private double Edge(double width) => Math.Clamp(width * _slope, Sharpest, _rate / 8);

    private int Half(double transition) => FirDesign.Half(Math.Clamp(transition, Sharpest, _rate / 8), _rate, Attenuation);

    private Taps Design(double low, double high)
    {
        double width = high - low, middle = (low + high) / 2;
        var shape = FirDesign.LowPass(width / 2, Edge(width), _rate, Attenuation);
        float[] re = new float[shape.Length], im = new float[shape.Length];
        for (int n = 0; n < shape.Length; n++)
        {
            // Turned around: in the order in which the samples lie.
            double angle = 2 * Math.PI * middle / _rate * (shape.Length / 2 - n);
            (re[n], im[n]) = ((float)(shape[n] * Math.Cos(angle)), (float)(shape[n] * Math.Sin(angle)));
        }
        return new(re, im, 0);
    }

    /// <summary>Filters in place. As many samples come out as go in.</summary>
    public void Process(Span<float> i, Span<float> q)
    {
        if (_count + i.Length > _i.Length)
        {
            // Only what the longest filter looks back on is still needed.
            int room = _past + Math.Max(Math.Max(4096, _past), 2 * i.Length);
            float[] ni = room > _i.Length ? new float[room] : _i, nq = room > _q.Length ? new float[room] : _q;
            _i.AsSpan(_count - _past, _past).CopyTo(ni);
            _q.AsSpan(_count - _past, _past).CopyTo(nq);
            (_i, _q, _count) = (ni, nq, _past);
        }
        i.CopyTo(_i.AsSpan(_count));
        q.CopyTo(_q.AsSpan(_count));
        for (int n = 0; n < i.Length; n++)
        {
            int last = _count + n;
            var (re, im) = Apply(_now, last);
            if (_next is not null)
            {
                float part = (float)++_faded / _fadeLength;
                var (nextRe, nextIm) = Apply(_next, last);
                (re, im) = (re + (nextRe - re) * part, im + (nextIm - im) * part);
                if (_faded >= _fadeLength) (_now, _next) = (_next, null);
            }
            (i[n], q[n]) = (re, im);
        }
        _count += i.Length;
    }

    private (float Re, float Im) Apply(Taps taps, int last)
    {
        if (taps.Re.Length == 0) return (0, 0);
        int from = last - taps.Wait - taps.Half;
        ReadOnlySpan<float> i = _i.AsSpan(from, taps.Re.Length), q = _q.AsSpan(from, taps.Re.Length);
        return (Fir.Dot(i, taps.Re) - Fir.Dot(q, taps.Im), Fir.Dot(q, taps.Re) + Fir.Dot(i, taps.Im));
    }

    /// <param name="Wait">How many samples its middle lies behind the newest one.</param>
    private sealed record Taps(float[] Re, float[] Im, int Wait)
    {
        public static readonly Taps Silent = new([], [], 0);
        public int Half => Re.Length / 2;
    }
}
