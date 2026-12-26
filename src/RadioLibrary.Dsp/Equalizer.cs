namespace RadioLibrary.Dsp;

/// <summary>Makes a range of the sound louder or softer.</summary>
/// <param name="Frequency">In Hz, its middle.</param>
/// <param name="Gain">In dB, at the middle.</param>
/// <param name="Octaves">How wide it is.</param>
public sealed record EqBand(double Frequency, double Gain, double Octaves = 1);

/// <summary>One filter of second order, after the cookbook of Robert Bristow-Johnson.</summary>
internal struct Biquad
{
    private double _b0, _b1, _b2, _a1, _a2, _x, _y;

    private void Set(double b0, double b1, double b2, double a0, double a1, double a2) =>
        (_b0, _b1, _b2, _a1, _a2) = (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);

    public void SetHighPass(double hz, double quality, double rate)
    {
        double w = 2 * Math.PI * hz / rate, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * quality);
        Set((1 + cos) / 2, -1 - cos, (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
    }

    public void SetPeak(EqBand band, double rate)
    {
        double w = 2 * Math.PI * band.Frequency / rate, cos = Math.Cos(w), sin = Math.Sin(w), a = Math.Pow(10, band.Gain / 40);
        double alpha = sin * Math.Sinh(Math.Log(2) / 2 * band.Octaves * w / sin);
        Set(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
    }

    public void Process(Span<float> sound)
    {
        for (int n = 0; n < sound.Length; n++)
        {
            double v = sound[n], y = _b0 * v + _x;
            _x = _b1 * v - _a1 * y + _y;
            _y = _b2 * v - _a2 * y;
            sound[n] = (float)y;
        }
    }
}

/// <summary>What is done to the sound after the demodulator: notch, low cut, noise reduction and equalizer, in this order.</summary>
internal sealed class SoundTools(int rate)
{
    private readonly NotchBank _notch = new(rate);
    private ToneFinder? _finder;
    private NoiseReducer? _reducer;
    private Biquad[] _lowCut = [], _bands = [];
    private double _cutAt;
    private IReadOnlyList<EqBand>? _bandsOf;

    public double[] Tones => _finder?.Tones ?? [];

    /// <param name="right">Empty for one channel.</param>
    /// <param name="notch">Whether the notch works here. Where there is a volume control, it comes before that.</param>
    public void Process(Span<float> left, Span<float> right, ReceiverSettings s, double lowCut, bool notch)
    {
        if (notch) Notch(left, right, s);
        else _finder = null;

        if (lowCut != _cutAt)
        {
            if (lowCut <= 0) _lowCut = [];
            else
            {
                if (_lowCut.Length == 0) _lowCut = new Biquad[4];
                // Two for each channel: together, a Butterworth of the fourth order
                for (int n = 0; n < 4; n++) _lowCut[n].SetHighPass(Math.Min(lowCut, rate * 0.45), n % 2 == 0 ? 0.5412 : 1.3066, rate);
            }
            _cutAt = lowCut;
        }
        Run(_lowCut, left, right);

        if (s.NoiseReduction <= 0 || s.IsForData) _reducer = null;
        else (_reducer ??= new(rate)).Process(left, right, s.NoiseReduction);

        if (!ReferenceEquals(s.Equalizer, _bandsOf))
        {
            var bands = s.Equalizer.Where(b => b.Frequency < rate * 0.45).ToArray();
            if (_bands.Length != 2 * bands.Length) _bands = new Biquad[2 * bands.Length];
            for (int n = 0; n < _bands.Length; n++) _bands[n].SetPeak(bands[n % bands.Length], rate);
            _bandsOf = s.Equalizer;
        }
        Run(_bands, left, right);
    }

    /// <summary>The first half is for the left channel, the second for the right.</summary>
    private static void Run(Biquad[] filters, Span<float> left, Span<float> right)
    {
        int half = filters.Length / 2;
        for (int n = 0; n < half; n++) filters[n].Process(left);
        if (!right.IsEmpty) for (int n = half; n < filters.Length; n++) filters[n].Process(right);
    }

    private void Notch(Span<float> left, Span<float> right, ReceiverSettings s)
    {
        if (!s.AutoNotch) _finder = null;
        // The left alone will do: a whistle comes from the transmission, and is in both.
        else (_finder ??= new(rate)).Process(left);
        if (s.Notches.Count == 0 && _finder is null && _notch.IsEmpty) return;
        _notch.Set([.. s.Notches.Concat(Tones).Where(hz => hz < rate / 2.0).SelectMany(hz => new[] { hz, -hz })]);
        if (_notch.IsEmpty) return;
        // Two real channels as one of complex samples: with each frequency and its mirror image, they do not mix.
        if (!right.IsEmpty) { _notch.Process(left, right, s.NotchWidth); return; }
        _notch.Process(left, new float[left.Length], s.NotchWidth);
    }
}
