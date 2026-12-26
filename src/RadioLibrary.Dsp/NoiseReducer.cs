using System.Numerics;

namespace RadioLibrary.Dsp;

/// <summary>
/// Takes steady noise out of a voice: it learns how strong the noise is at each frequency, and turns down those where
/// there is little else. One channel or two, which are turned down together so that nothing moves from side to side.
/// </summary>
/// <remarks>
/// The noise is estimated after Gerkmann and Hendriks, "Unbiased MMSE-based noise power estimation" (2012), and the gain is
/// that of Wiener with the decision-directed estimate of Ephraim and Malah (1984).
/// </remarks>
internal sealed class NoiseReducer
{
    private readonly int _size, _hop;
    private readonly Fft _fft;
    private readonly double[] _window, _noise, _presence, _last;
    private readonly Complex[] _input, _work;
    private readonly Complex[] _sum;
    private int _at, _frames;

    public NoiseReducer(int rate)
    {
        // 21 ms at 48 kHz: short against a syllable, and long enough to tell the tones of a voice apart.
        _size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(64, rate * 0.016));
        _hop = _size / 2;
        _fft = new(_size);
        // Used on the way in and on the way out: its squares, half a window apart, add up to 1.
        _window = [.. Enumerable.Range(0, _size).Select(n => Math.Sin(Math.PI * n / _size))];
        (_noise, _presence, _last) = (new double[_hop + 1], new double[_hop + 1], new double[_hop + 1]);
        (_input, _work, _sum) = (new Complex[_size], new Complex[_size], new Complex[_size]);
    }

    /// <summary>In samples, how much later the sound comes out.</summary>
    public int Delay => _size;

    /// <param name="right">Empty for one channel.</param>
    /// <param name="strength">From 0 to 1.</param>
    public void Process(Span<float> left, Span<float> right, double strength)
    {
        for (int n = 0; n < left.Length; n++)
        {
            // Two real channels fit into one complex transform.
            _input[_hop + _at] = new(left[n], right.IsEmpty ? 0 : right[n]);
            left[n] = (float)_sum[_at].Real;
            if (!right.IsEmpty) right[n] = (float)_sum[_at].Imaginary;
            if (++_at < _hop) continue;
            _at = 0;
            Frame(strength);
        }
    }

    private void Frame(double strength)
    {
        Array.Copy(_sum, _hop, _sum, 0, _hop);
        Array.Clear(_sum, _hop, _hop);
        double total = 0;
        for (int n = 0; n < _size; n++)
        {
            _work[n] = _input[n] * _window[n];
            total += Power(_work[n]);
        }
        Array.Copy(_input, _hop, _input, 0, _hop);
        // A closed squelch says nothing about the noise.
        if (total < 1e-12 * _size) return;

        _fft.Transform(_work);
        double least = Math.Pow(10, -1.2 * strength);       // 24 dB
        for (int k = 0; k <= _hop; k++)
        {
            int mirror = (_size - k) % _size;
            double power = (Power(_work[k]) + Power(_work[mirror])) / 2, noise = Noise(k, power);
            double over = power / noise, before = _last[k] / noise;
            double ratio = 0.96 * before + 0.04 * Math.Max(over - 1, 0);
            double gain = ratio / (1 + ratio);
            _last[k] = gain * gain * power;
            gain = Math.Max(gain, least);
            _work[k] *= gain;
            if (mirror != k) _work[mirror] *= gain;
        }
        _frames++;

        // Backwards: the same transform with real and imaginary parts changed over.
        for (int n = 0; n < _size; n++) _work[n] = new(_work[n].Imaginary, _work[n].Real);
        _fft.Transform(_work);
        for (int n = 0; n < _size; n++) _sum[n] += new Complex(_work[n].Imaginary, _work[n].Real) * (_window[n] / _size);
    }

    /// <summary>What part of the power is noise: all of it if it is as strong as the noise was, and none if it stands out.</summary>
    private double Noise(int k, double power)
    {
        const double expected = 31.6;       // 15 dB, a voice where there is one
        double noise = _noise[k];
        // At first all is taken for noise.
        if (_frames < 8) noise = Math.Max(1e-20, noise + (power - noise) / (_frames + 1));
        else
        {
            double voice = 1 / (1 + (1 + expected) * Math.Exp(-Math.Min(power / noise, 200) * expected / (1 + expected)));
            _presence[k] = 0.9 * _presence[k] + 0.1 * voice;
            // Noise that has become louder must not count as a voice for ever.
            if (_presence[k] > 0.99) voice = Math.Min(voice, 0.99);
            noise = Math.Max(1e-20, 0.8 * noise + 0.2 * (voice * noise + (1 - voice) * power));
        }
        return _noise[k] = noise;
    }

    private static double Power(Complex z) => z.Real * z.Real + z.Imaginary * z.Imaginary;
}
