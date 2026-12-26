using System.Numerics;

namespace RadioLibrary.Dsp;

/// <summary>Reads text that is sent as sound. Feed it with the sound of a <see cref="Receiver"/>, one channel.</summary>
/// <remarks>Use it from one thread. The properties may be read from any.</remarks>
public abstract class TextDecoder
{
    private protected TextDecoder(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 6000);
        SampleRate = sampleRate;
    }

    public int SampleRate { get; }

    /// <summary>Whether there is a signal that it can read. Without one it writes nothing.</summary>
    public abstract bool HasSignal { get; }

    /// <summary>Takes sound, in blocks of any size.</summary>
    /// <returns>The text that has become clear by now, which may be nothing.</returns>
    public abstract string Process(ReadOnlySpan<float> sound);

    /// <summary>Starts anew: another station.</summary>
    public abstract void Reset();

    private protected static double CheckedTone(double hertz, int rate) =>
        hertz > 0 && hertz < rate / 2.0 ? hertz : throw new ArgumentOutOfRangeException(nameof(hertz), "The tone must lie above 0 and below half the sample rate.");
}

/// <summary>Turns, one step for each sample. To move a tone down to 0 Hz.</summary>
internal struct Oscillator
{
    private Complex _now, _step;
    private int _count;

    public Oscillator() => _now = _step = 1;

    public void Tune(double hertz, double rate) => _step = Complex.FromPolarCoordinates(1, -2 * Math.PI * hertz / rate);

    public Complex Next()
    {
        var now = _now;
        _now *= _step;
        // Rounding makes it longer or shorter, very slowly.
        if ((++_count & 1023) == 0) _now /= _now.Magnitude;
        return now;
    }
}

/// <summary>How strong one tone was during the last bit.</summary>
internal sealed class ToneWindow
{
    private readonly Complex[] _ring;
    private Oscillator _oscillator = new();
    private Complex _sum;
    private int _at;

    public ToneWindow(double hertz, int length, double rate)
    {
        _ring = new Complex[Math.Max(1, length)];
        _oscillator.Tune(hertz, rate);
    }

    public double Next(float v)
    {
        var z = v * _oscillator.Next();
        _sum += z - _ring[_at];
        _ring[_at] = z;
        if (++_at == _ring.Length)
        {
            _at = 0;
            // Rounding would add up.
            _sum = 0;
            foreach (var old in _ring) _sum += old;
        }
        return _sum.Magnitude / _ring.Length;
    }
}
