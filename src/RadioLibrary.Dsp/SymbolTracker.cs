using System.Numerics;

namespace RadioLibrary.Dsp;

/// <summary>
/// Finds the symbols of a PSK or QAM signal: takes out what is left of the carrier, follows the clock, and gives one point
/// for each symbol. That is what a constellation display shows, and a decoder begins with.
/// </summary>
/// <remarks>
/// Feed it with what a <see cref="Receiver"/> gives with <see cref="DemodMode.Raw"/>. <see cref="SignalAnalyzer"/> tells the
/// modulation and the symbol rate. Which of the possible phases is the right one cannot be known from the symbols alone.
/// Use it from one thread.
/// </remarks>
public sealed class SymbolTracker
{
    private const int Piece = 128;      // samples taken at once
    private const int Look = 256;       // symbols to measure the carrier from

    private readonly int _rate, _times;
    private readonly double _symbolRate, _nominal;
    private readonly Complex[] _points;
    private readonly Fir _shapeI, _shapeQ;
    private readonly Complex[] _seen = new Complex[Look];
    private readonly Fft _fft = new(4096);
    private readonly float[] _i = new float[Piece], _q = new float[Piece], _i2 = new float[Piece + 1], _q2 = new float[Piece + 1];
    private float[] _corrected = [], _symbols = [];

    // The carrier: a coarse correction before the filter, and a loop after it, in radians
    private double _coarse, _coarsePhase, _phase, _turn;
    // The clock, in symbols, and the line that tells whether it is right
    private double _clock, _step, _lineRe, _lineIm;
    private Complex _z1, _z2, _z3;
    private double _power, _error = 1;
    private int _measured, _bad;
    private bool _tracking, _odd;

    /// <param name="sampleRate">Of the IQ samples, at least three for each symbol.</param>
    /// <param name="symbolRate">Within half a percent.</param>
    /// <param name="modulation">BPSK, QPSK, π/4-QPSK, 8PSK or QAM, which is taken for 16-QAM.</param>
    /// <param name="rollOff">Of the filter in the transmitter, from 0.1 to 1. Most take 0.2 to 0.35.</param>
    public SymbolTracker(int sampleRate, double symbolRate, SignalKind modulation, double rollOff = 0.35)
    {
        if (!(symbolRate > 0) || symbolRate * 3 > sampleRate) throw new ArgumentOutOfRangeException(nameof(symbolRate), "It takes at least three samples for each symbol.");
        if (!(rollOff is >= 0.1 and <= 1)) throw new ArgumentOutOfRangeException(nameof(rollOff), "0.1 to 1.");
        (_rate, _symbolRate, Modulation) = (sampleRate, symbolRate, modulation);
        _points = [.. Points(modulation)];
        _times = modulation switch { SignalKind.Bpsk => 2, SignalKind.Psk8 => 8, _ => 4 };
        _nominal = _step = symbolRate / sampleRate;
        var shape = RootRaisedCosine(_nominal, rollOff);
        (_shapeI, _shapeQ) = (new(shape), new(shape));
    }

    public SignalKind Modulation { get; }

    /// <summary>In Hz, how far the carrier is above the middle.</summary>
    /// <remarks>It is found up to a quarter of the symbol rate away with BPSK, an eighth with QPSK and QAM, and a sixteenth with 8PSK.</remarks>
    public double CarrierOffset => _coarse * _rate / (2 * Math.PI) + _turn * _symbolRate / (2 * Math.PI);

    /// <summary>In dB, how close the symbols are to where they belong, called MER.</summary>
    /// <remarks>It says little without <see cref="IsLocked"/>, as a point is never far from one of many places.</remarks>
    public double ErrorRatio => -10 * Math.Log10(Math.Max(_error, 1e-9));

    /// <summary>Whether it follows the signal.</summary>
    /// <remarks>Points spread evenly over a circle are close to one of four or eight places too: that gives 7 and 13 dB.</remarks>
    public bool IsLocked => _tracking && ErrorRatio > Modulation switch { SignalKind.Bpsk => 5, SignalKind.Psk8 => 15, SignalKind.Qam => 14, _ => 9 };

    /// <summary>The signal of the last block between the symbols too, filtered and with the carrier taken out: I and Q in turn, for an eye diagram.</summary>
    public ReadOnlySpan<float> Waveform => _corrected.AsSpan(0, _waveform);
    private int _waveform, _made;

    /// <summary>Whether a modulation has a constellation, so that this class can follow it.</summary>
    public static bool HasPoints(SignalKind modulation) =>
        modulation is SignalKind.Bpsk or SignalKind.Qpsk or SignalKind.Pi4Qpsk or SignalKind.Psk8 or SignalKind.Qam;

    /// <summary>Where the symbols belong, with a mean power of 1.</summary>
    public static IReadOnlyList<Complex> Points(SignalKind modulation) => modulation switch
    {
        SignalKind.Bpsk => [1, -1],
        SignalKind.Qpsk => [.. Circle(4, 0.5)],
        SignalKind.Pi4Qpsk or SignalKind.Psk8 => [.. Circle(8, 0)],
        SignalKind.Qam => [.. from i in new[] { -3, -1, 1, 3 } from q in new[] { -3, -1, 1, 3 } select new Complex(i, q) / Math.Sqrt(10)],
        _ => throw new ArgumentOutOfRangeException(nameof(modulation), modulation, "This has no constellation."),
    };

    private static IEnumerable<Complex> Circle(int count, double from) => Enumerable.Range(0, count).Select(n => Complex.FromPolarCoordinates(1, 2 * Math.PI * (n + from) / count));

    /// <summary>The half of the filter that the receiver has; the transmitter has the other.</summary>
    private static float[] RootRaisedCosine(double step, double a)
    {
        int half = (int)Math.Ceiling(5 / step);
        var taps = new float[2 * half + 1];
        for (int n = -half; n <= half; n++)
        {
            double t = n * step, x = 4 * a * t, v;
            if (n == 0) v = 1 - a + 4 * a / Math.PI;
            else if (Math.Abs(Math.Abs(x) - 1) < 1e-6) v = a / Math.Sqrt(2) * ((1 + 2 / Math.PI) * Math.Sin(Math.PI / (4 * a)) + (1 - 2 / Math.PI) * Math.Cos(Math.PI / (4 * a)));
            else v = (Math.Sin(Math.PI * t * (1 - a)) + x * Math.Cos(Math.PI * t * (1 + a))) / (Math.PI * t * (1 - x * x));
            taps[n + half] = (float)(v * step);
        }
        return taps;
    }

    /// <summary>Starts anew: another signal.</summary>
    public void Reset()
    {
        (_coarse, _phase, _turn, _step, _lineRe, _lineIm, _power, _error) = (0, 0, 0, _nominal, 0, 0, 0, 1);
        (_measured, _bad, _tracking) = (0, 0, false);
    }

    /// <summary>Takes a block of any size.</summary>
    /// <param name="iq">I and Q in turn.</param>
    /// <returns>The symbols in it, I and Q in turn, with a mean power of 1. It is overwritten by the next call.</returns>
    public ReadOnlySpan<float> Process(ReadOnlySpan<float> iq)
    {
        if (iq.Length % 2 != 0) throw new ArgumentException("IQ samples come in pairs.", nameof(iq));
        int count = iq.Length / 2;
        if (_corrected.Length < 2 * (count + 1))
        {
            int room = count + count / 4 + 1;
            _corrected = new float[2 * room];
            _symbols = new float[2 * ((int)(room * _nominal * 1.02) + 2)];
        }
        // In short pieces: a carrier that has just been measured must count from here on, and not from the next block.
        (_made, _waveform) = (0, 0);
        for (int at = 0; at < iq.Length; at += 2 * Piece) Take(iq.Slice(at, Math.Min(2 * Piece, iq.Length - at)));
        return _symbols.AsSpan(0, 2 * _made);
    }

    private void Take(ReadOnlySpan<float> iq)
    {
        int count = iq.Length / 2;
        for (int n = 0; n < count; n++)
        {
            float c = (float)Math.Cos(_coarsePhase), s = (float)-Math.Sin(_coarsePhase);
            (_i[n], _q[n]) = (iq[2 * n] * c - iq[2 * n + 1] * s, iq[2 * n] * s + iq[2 * n + 1] * c);
            _coarsePhase = Math.IEEERemainder(_coarsePhase + _coarse, 2 * Math.PI);
        }
        _shapeI.Process(_i.AsSpan(0, count), _i2);
        count = _shapeQ.Process(_q.AsSpan(0, count), _q2);

        const double slow = 1 / 200.0;
        for (int n = 0; n < count; n++)
        {
            Complex raw = new(_i2[n], _q2[n]), z = raw * Complex.FromPolarCoordinates(1, -_phase);
            _phase += _turn * _step;
            double power = raw.Real * raw.Real + raw.Imaginary * raw.Imaginary, scale = _power > 1e-30 ? 1 / Math.Sqrt(_power) : 0;
            (_corrected[_waveform++], _corrected[_waveform++]) = ((float)(z.Real * scale), (float)(z.Imaginary * scale));

            // The strength swings once for each symbol, and is highest in the middle of one.
            _clock += _step;
            double angle = -2 * Math.PI * _clock, weight = slow * _step;
            (_lineRe, _lineIm) = (_lineRe + (power * Math.Cos(angle) - _lineRe) * weight, _lineIm + (power * Math.Sin(angle) - _lineIm) * weight);
            if (_clock >= 1)
            {
                _clock -= 1;
                // One sample late, so that the curve has two points on either side.
                var symbol = Between(_z3, _z2, _z1, z, 1 - Math.Clamp(_clock / _step, 0, 1));
                double size = symbol.Real * symbol.Real + symbol.Imaginary * symbol.Imaginary;
                _power = _power <= 0 ? size : _power + (size - _power) * slow;
                symbol /= Math.Sqrt(Math.Max(_power, 1e-30));
                (_symbols[2 * _made], _symbols[2 * _made + 1]) = ((float)symbol.Real, (float)symbol.Imaginary);
                _made++;
                Follow(symbol);

                // The point taken lies one sample back.
                double late = Math.Atan2(_lineIm, _lineRe) / (2 * Math.PI) - _step;
                late -= Math.Round(late);
                _step = Math.Clamp(_step * (1 + 1e-4 * late), _nominal * 0.99, _nominal * 1.01);
                double shift = 0.02 * late, c = Math.Cos(-2 * Math.PI * shift), s = Math.Sin(-2 * Math.PI * shift);
                _clock += shift;
                (_lineRe, _lineIm) = (_lineRe * c - _lineIm * s, _lineRe * s + _lineIm * c);
            }
            (_z3, _z2, _z1) = (_z2, _z1, z);
        }
    }

    private static Complex Between(Complex a, Complex b, Complex c, Complex d, double t) =>
        b + 0.5 * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));

    private void Follow(Complex symbol)
    {
        // Every second symbol of π/4-QPSK is turned by an eighth. Without that it is QPSK.
        _odd = !_odd;
        if (Modulation == SignalKind.Pi4Qpsk && _odd) symbol *= Complex.FromPolarCoordinates(1, -Math.PI / 4);
        double size = symbol.Magnitude;
        // Of 16-QAM only the inner and the outer points lie on the diagonals.
        bool tells = Modulation != SignalKind.Qam || size * size is < 0.5 or > 1.45;
        var raised = Complex.FromPolarCoordinates(tells ? 1 : 0, symbol.Phase * _times);
        if (_times == 4) raised = -raised;

        if (!_tracking)
        {
            _seen[_measured++] = raised;
            if (_measured == Look) Measure();
            return;
        }
        if (tells)
        {
            double error = raised.Phase / _times;
            _turn = Math.Clamp(_turn + 0.004 * error, -0.3, 0.3);
            _phase += 0.09 * error;
        }
        _phase = Math.IEEERemainder(_phase, 2 * Math.PI);
        double miss = double.MaxValue;
        // π/4-QPSK has been turned back to four points.
        foreach (var point in Modulation == SignalKind.Pi4Qpsk ? Four : _points)
        {
            var off = symbol - point;
            miss = Math.Min(miss, off.Real * off.Real + off.Imaginary * off.Imaginary);
        }
        _error += (miss - _error) * 0.01;
        _bad = IsLocked ? 0 : _bad + 1;
        // It has lost the carrier, or never had it. The next search begins in the middle: from a wrong place it would find a wrong one.
        if (_bad == 3 * Look) (_tracking, _measured, _bad, _coarse, _turn) = (false, 0, 0, 0, 0);
    }

    private static readonly Complex[] Four = [.. Circle(4, 0.5)];

    /// <summary>Raised to the number of phases, all symbols are one. What still turns is the carrier.</summary>
    private void Measure()
    {
        var work = new Complex[_fft.Size];
        for (int n = 0; n < Look; n++) work[n] = _seen[n] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * n / Look));
        _fft.Transform(work);
        int top = 0;
        for (int n = 1; n < work.Length; n++) if (work[n].Magnitude > work[top].Magnitude) top = n;
        double turns = (double)(top >= work.Length / 2 ? top - work.Length : top) / work.Length / _times;
        // Per symbol to per sample
        _coarse += (2 * Math.PI * turns + _turn) * _nominal;
        // The phase is found by the loop. Its frequency is right now.
        (_turn, _tracking, _measured, _error) = (0, true, 0, 1);
    }
}
