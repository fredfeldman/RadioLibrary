using System.Numerics;

namespace RadioLibrary.Dsp;

/// <summary>Finds tones that stand still in sound: carriers and whistles, but not a voice, which never keeps its pitch.</summary>
internal sealed class ToneFinder
{
    private const int Most = 8;

    private sealed class Candidate
    {
        public double Hz, Level;
        public int Seen, Missed;
        public bool IsTone;
    }

    private readonly int _size;
    private readonly double _binHz;
    private readonly Fft _fft;
    private readonly double[] _window, _power;
    private readonly Complex[] _work;
    private readonly float[] _ring;
    private readonly List<Candidate> _candidates = [];
    private double[] _tones = [];
    private int _at, _until;

    public ToneFinder(double rate)
    {
        // A sixth of a second, looked at four times over.
        _size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(256, rate * 0.12));
        _binHz = rate / _size;
        _fft = new(_size);
        _window = Fft.Window(FftWindow.Hann, _size);
        (_work, _ring, _power) = (new Complex[_size], new float[_size], new double[_size / 2]);
        _until = _size;
    }

    /// <summary>In Hz. A new array when they change; may be read from any thread.</summary>
    public double[] Tones => Volatile.Read(ref _tones);

    public void Process(ReadOnlySpan<float> sound)
    {
        foreach (float v in sound)
        {
            _ring[_at] = v;
            _at = (_at + 1) % _size;
            if (--_until > 0) continue;
            _until = _size / 4;
            Look();
        }
    }

    private void Look()
    {
        for (int n = 0; n < _size; n++) _work[n] = _ring[(_at + n) % _size] * _window[n];
        _fft.Transform(_work);
        for (int k = 0; k < _power.Length; k++) _power[k] = _work[k].Real * _work[k].Real + _work[k].Imaginary * _work[k].Imaginary;

        // What is 60 dB weaker than all the rest is not heard.
        double least = Math.Max(1e-9, 1e-6 * _power.Sum());
        var peaks = new List<(double Hz, double Power)>();
        Span<double> around = stackalloc double[49];
        for (int k = Math.Max(26, (int)(50 / _binHz)); k < _power.Length - 26; k++)
        {
            if (_power[k] < least || _power[k] < _power[k - 1] || _power[k] <= _power[k + 1] || _power[k] < 30 * _power[k - 4] || _power[k] < 30 * _power[k + 4]) continue;
            _power.AsSpan(k - 24, 49).CopyTo(around);
            around.Sort();
            if (_power[k] < 40 * around[24]) continue;
            double a = Math.Log(_power[k - 1] + 1e-30), b = Math.Log(_power[k]), c = Math.Log(_power[k + 1] + 1e-30);
            peaks.Add(((k + 0.5 * (a - c) / (a - 2 * b + c)) * _binHz, _power[k]));
        }

        foreach (var candidate in _candidates) candidate.Missed++;
        foreach (var (hz, power) in peaks.OrderByDescending(p => p.Power).Take(2 * Most))
        {
            var known = _candidates.Where(c => Math.Abs(c.Hz - hz) < _binHz).MinBy(c => Math.Abs(c.Hz - hz));
            if (known is null) { _candidates.Add(new() { Hz = hz, Level = power, Seen = 1 }); continue; }
            bool steady = power < known.Level * 4 && power > known.Level / 4;
            known.Seen = steady ? known.Seen + 1 : 1;
            known.Hz += (hz - known.Hz) * 0.5;
            known.Level += (power - known.Level) * 0.5;
            known.Missed = 0;
            // Half a second or more. A voice does not hold a pitch to a few Hz for that long.
            if (known.Seen >= 12) known.IsTone = true;
        }
        _candidates.RemoveAll(c => c.Missed > (c.IsTone ? 10 : 1));

        double[] tones = [.. _candidates.Where(c => c.IsTone).OrderByDescending(c => c.Level).Take(Most).Select(c => c.Hz)];
        if (!tones.SequenceEqual(_tones)) Volatile.Write(ref _tones, tones);
    }
}

/// <summary>Takes single frequencies out of IQ samples, or out of real sound as the frequency and its mirror image.</summary>
internal sealed class NotchBank(double rate)
{
    private struct Notch
    {
        public double Hz, Cos, Sin, InI, InQ, OutI, OutQ;
    }

    private Notch[] _notches = [];

    /// <summary>In Hz, negative ones too. Those that move only a little go on without a click.</summary>
    public void Set(ReadOnlySpan<double> frequencies)
    {
        bool same = frequencies.Length == _notches.Length;
        for (int n = 0; same && n < _notches.Length; n++) same = _notches[n].Hz == frequencies[n];
        if (same) return;
        var before = _notches;
        _notches = new Notch[frequencies.Length];
        for (int n = 0; n < _notches.Length; n++)
        {
            double hz = frequencies[n], angle = 2 * Math.PI * hz / rate;
            foreach (var old in before) if (Math.Abs(old.Hz - hz) < 20) _notches[n] = old;
            (_notches[n].Hz, _notches[n].Cos, _notches[n].Sin) = (hz, Math.Cos(angle), Math.Sin(angle));
        }
    }

    public bool IsEmpty => _notches.Length == 0;

    /// <param name="width">In Hz, between the points where 3 dB are lost.</param>
    public void Process(Span<float> i, Span<float> q, double width)
    {
        double r = Math.Exp(-Math.PI * width / rate), gain = (1 + r) / 2;
        for (int k = 0; k < _notches.Length; k++)
        {
            ref var z = ref _notches[k];
            for (int n = 0; n < i.Length; n++)
            {
                // A zero on the circle and a pole just inside: y = g (x - e x') + r e y', with e the turn per sample.
                double a = r * z.OutI - gain * z.InI, b = r * z.OutQ - gain * z.InQ;
                (z.InI, z.InQ) = (i[n], q[n]);
                (z.OutI, z.OutQ) = (gain * i[n] + a * z.Cos - b * z.Sin, gain * q[n] + a * z.Sin + b * z.Cos);
                (i[n], q[n]) = ((float)z.OutI, (float)z.OutQ);
            }
        }
    }
}
