namespace RadioLibrary.Dsp;

/// <summary>
/// What a broadcast FM station sends beside the mono sound: a pilot tone at 19 kHz, the difference of left and right around
/// 38 kHz, and RDS around 57 kHz. All three hang on the pilot, so one oscillator serves them.
/// </summary>
internal sealed class FmMultiplex
{
    private const int Every = 16;       // samples per step of the loop
    private const double Doubt = 0.002; // unsteadiness to begin with: a real pilot is believed after a quarter of a second

    private readonly double _nominal, _smooth, _loop, _limit, _average;
    private readonly float _ramp;
    private readonly bool _hasStereo;
    private readonly RdsReceiver? _rds;
    private float[] _i = [], _q = [];
    private int _buffered, _untilLoop = Every;

    // The oscillator, and its turn per sample
    private double _re = 1, _im, _stepRe, _stepIm, _step;
    // The pilot against the oscillator, through two low-passes
    private double _aRe, _aIm, _pilotRe, _pilotIm;
    private double _level, _noise = Doubt;
    private float _blend;

    public FmMultiplex(double rate)
    {
        _nominal = 2 * Math.PI * 19000 / rate;
        _smooth = 1 - Math.Exp(-2 * Math.PI * 50 / rate);
        _loop = 2 * Math.PI * Every / rate;
        _limit = 2 * Math.PI * 20 / rate;
        _average = 1 - Math.Exp(-Every / (0.1 * rate));
        _ramp = (float)(1 / (0.05 * rate));
        _hasStereo = rate >= 110e3;
        if (rate >= 124e3) _rds = new(rate);
        SetStep();
    }

    public bool PilotFound { get; private set; }
    public RdsData Rds => _rds?.Data ?? RdsData.None;

    /// <summary>Another station: forgets all about the last one.</summary>
    public void Reset()
    {
        (_aRe, _aIm, _pilotRe, _pilotIm, _level, _noise, _step) = (0, 0, 0, 0, 0, Doubt, 0);
        PilotFound = false;
        _rds?.Reset();
        SetStep();
    }

    private void SetStep() => (_stepRe, _stepIm) = (Math.Cos(_nominal + _step), Math.Sin(_nominal + _step));

    /// <summary>Makes room for the samples of a block.</summary>
    public void Begin(int count)
    {
        if (_i.Length < count) (_i, _q) = (new float[count + count / 4], new float[count + count / 4]);
        _buffered = 0;
    }

    /// <summary>One sample of the demodulated signal to left and right, before any low-pass.</summary>
    public (float Left, float Right) Next(float v, bool stereo)
    {
        double c = _re, s = _im;
        _aRe += (v * c - _aRe) * _smooth;
        _aIm += (-v * s - _aIm) * _smooth;
        _pilotRe += (_aRe - _pilotRe) * _smooth;
        _pilotIm += (_aIm - _pilotIm) * _smooth;

        if (_rds is not null)
        {
            // Three times the angle of the pilot
            _i[_buffered] = (float)(v * (4 * c * c - 3) * c);
            _q[_buffered++] = (float)(-v * (3 - 4 * s * s) * s);
        }
        _blend = Math.Clamp(_blend + (stereo && PilotFound ? _ramp : -_ramp), 0, 1);
        // The oscillator runs a quarter turn behind the pilot, which turns the sign at twice its angle.
        float side = (float)(-4 * s * c * v) * _blend;

        (_re, _im) = (c * _stepRe - s * _stepIm, c * _stepIm + s * _stepRe);
        if (--_untilLoop == 0) Follow();
        return (v + side, v - side);
    }

    private void Follow()
    {
        _untilLoop = Every;
        double size = Math.Sqrt(_pilotRe * _pilotRe + _pilotIm * _pilotIm), turn = 0;
        // Stations send the pilot at 8 to 10 % of the swing, and half of it arrives here.
        if (size > 0.02)
        {
            double error = Math.Atan2(_pilotIm, _pilotRe);
            // 12 Hz to catch the pilot. Then 5: it is steady, and the sound around it must not shake the oscillator.
            double loop = _loop * (PilotFound ? 5 : 12);
            turn = error * 2 * 0.707 * loop;
            _step = Math.Clamp(_step + error * loop * loop / Every, -_limit, _limit);
        }
        else _step *= 0.99;
        SetStep();
        double length = Math.Sqrt(_re * _re + _im * _im), a = Math.Cos(turn) / length, b = Math.Sin(turn) / length;
        (_re, _im) = (_re * a - _im * b, _re * b + _im * a);

        _level += (_pilotRe - _level) * _average;
        double off = _pilotRe - _level;
        _noise += (_pilotIm * _pilotIm + off * off - _noise) * _average;
        // Noise can be as strong as a pilot, but it is not as steady.
        double allowed = _level * (PilotFound ? 0.5 : 0.25);
        PilotFound = _hasStereo && _level > (PilotFound ? 0.018 : 0.025) && _noise < allowed * allowed;
    }

    /// <summary>Decodes the RDS of the block.</summary>
    public void End() => _rds?.Process(_i.AsSpan(0, _buffered), _q.AsSpan(0, _buffered));
}
