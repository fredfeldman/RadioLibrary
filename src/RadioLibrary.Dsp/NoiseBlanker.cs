namespace RadioLibrary.Dsp;

/// <summary>Cuts short pulses out of IQ samples, before a filter makes long ones of them: ignition, electric fences, switches.</summary>
internal sealed class NoiseBlanker
{
    private readonly int _ramp;
    private readonly float[] _ring;
    private readonly double _smooth;
    private double _mean;
    private float _gain = 1;
    private int _at, _hold;

    public NoiseBlanker(int sampleRate)
    {
        _ramp = Math.Max(2, (int)(sampleRate * 5e-6));
        // As late as it takes to close before the pulse comes.
        _ring = new float[4 * _ramp];
        _smooth = 1 - Math.Exp(-1 / (0.005 * sampleRate));
    }

    /// <summary>How many pulses there were.</summary>
    public long Pulses { get; private set; }

    /// <param name="threshold">In dB over the mean strength.</param>
    public void Process(ReadOnlySpan<float> iq, Span<float> output, double threshold)
    {
        double times = Math.Pow(10, threshold / 10);
        float step = 1f / _ramp;
        for (int n = 0; n < iq.Length; n += 2)
        {
            float i = iq[n], q = iq[n + 1];
            double power = i * i + q * q, limit = times * Math.Max(_mean, 1e-14);
            if (power > limit)
            {
                if (_hold == 0) Pulses++;
                _hold = 3 * _ramp;
                // The pulse counts for little. But what stays strong is a signal, and is let through after some milliseconds.
                power = limit;
            }
            else if (_hold > 0) _hold--;
            _mean += (power - _mean) * _smooth;

            _gain = Math.Clamp(_gain + (_hold > 0 ? -step : step), 0, 1);
            (output[n], output[n + 1]) = (_ring[_at] * _gain, _ring[_at + 1] * _gain);
            (_ring[_at], _ring[_at + 1]) = (i, q);
            _at = (_at + 2) % _ring.Length;
        }
    }
}
