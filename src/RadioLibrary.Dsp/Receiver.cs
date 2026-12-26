namespace RadioLibrary.Dsp;

/// <summary>
/// Listens to one signal among IQ samples: tunes, filters, demodulates, and gives sound at the rate asked for.
/// </summary>
/// <remarks>
/// Give the samples from one thread. <see cref="Settings"/> may be changed from any other, and count from the next block.
/// A new <see cref="ReceiverSettings.Offset"/>, squelch or volume leaves no click; a new filter or mode starts afresh.
/// </remarks>
public sealed class Receiver
{
    private readonly int _sampleRate;
    private readonly int[] _factors = [2, 3, 5, 7];
    private volatile ReceiverSettings _settings;
    private ReceiverSettings? _built;

    // Tuning
    private double _phaseRe = 1, _phaseIm;
    private Fir[] _stagesI = [], _stagesQ = [];
    private double _channelRate;
    // The channel filter: (I + jQ) with (re + j im)
    private Fir _reI = null!, _imQ = null!, _reQ = null!, _imI = null!;
    // Demodulation
    private float _lastI, _lastQ, _deEmphasis, _deEmphasisRight;
    private FmMultiplex? _multiplex;
    private RdsData _rds = RdsData.None;
    private double _carrier, _carrierWeight, _pitchPhase, _envelope, _power;
    private float _gate;
    // The carrier that SAM makes: its phase, its turn per sample, and the mean strength of the signal
    private double _loopPhase, _loopStep, _strength;
    private Resampler _resampler = null!, _resamplerQ = null!;

    // Against noise
    private readonly NoiseBlanker _blanker;
    private readonly SoundTools _tools;
    private NotchBank? _notch;
    private ToneFinder? _finder;
    private SubToneDecoder? _subTones;
    private bool _levelOpen = true;
    private double[] _notched = [];
    private float[] _clean = [];

    private float[] _i = [], _q = [], _a = [], _b = [], _c = [], _d = [], _sound = [], _soundQ = [], _output = [], _outputQ = [], _pairs = [];

    /// <param name="sampleRate">Of the IQ samples, in Hz. Any will do.</param>
    /// <param name="audioRate">Of the sound, in Hz. Any will do.</param>
    public Receiver(int sampleRate, int audioRate = 48000, ReceiverSettings? settings = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1000);
        ArgumentOutOfRangeException.ThrowIfLessThan(audioRate, 1000);
        _sampleRate = sampleRate;
        AudioRate = audioRate;
        (_blanker, _tools) = (new(sampleRate), new(audioRate));
        _settings = Checked(settings ?? ReceiverSettings.For(DemodMode.Nfm));
    }

    public int SampleRate => _sampleRate;
    public int AudioRate { get; }

    /// <summary>Change it from any thread.</summary>
    public ReceiverSettings Settings { get => _settings; set => _settings = Checked(value); }

    /// <summary>In dB, the power in the filter, smoothed. A carrier of amplitude 1 is 0.</summary>
    public double SignalLevel => 10 * Math.Log10(Volatile.Read(ref _power) + 1e-30);

    /// <summary>With <see cref="DemodMode.Wfm"/>, whether the station sends in stereo.</summary>
    public bool IsStereo { get; private set; }

    /// <summary>With <see cref="DemodMode.Wfm"/>, what the station tells about itself. Read it from any thread.</summary>
    /// <remarks>It is forgotten after a jump of 50 kHz, or 10 seconds without RDS. It needs samples at 124 kHz or more.</remarks>
    public RdsData Rds => Volatile.Read(ref _rds);

    /// <summary>Of the last block: as <see cref="ReceiverSettings.Channels"/> of its settings.</summary>
    public int Channels { get; private set; } = 1;

    /// <summary>With <see cref="DemodMode.Sam"/>, in Hz, how far the carrier is above the tuned frequency. Otherwise 0.</summary>
    public double CarrierOffset { get; private set; }

    /// <summary>With <see cref="DemodMode.Nfm"/>, the CTCSS tone or DCS code that is sent now, whatever the squelch. Null if there is none.</summary>
    public SubTone? SubTone => _subTones?.Found;

    /// <summary>In Hz in the sound, what <see cref="ReceiverSettings.AutoNotch"/> takes out now. Read it from any thread.</summary>
    public IReadOnlyList<double> NotchedTones => Volatile.Read(ref _notched);

    public bool SquelchOpen { get; private set; } = true;

    private static ReceiverSettings Checked(ReceiverSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (!(s.FilterHigh > s.FilterLow) || !double.IsFinite(s.FilterHigh - s.FilterLow)) throw new ArgumentException("The filter must end above its beginning.");
        if (!double.IsFinite(s.Offset)) throw new ArgumentException("The offset must be a number.");
        if (!(s.AudioCutoff > 0) || !(s.Deviation > 0) || !(s.AgcDecay > 0) || !(s.DeEmphasis >= 0)) throw new ArgumentException("Cutoff, deviation and decay must be above 0, and de-emphasis not below it.");
        if (!double.IsFinite(s.Gain)) throw new ArgumentException("The gain must be a number.");
        if (double.IsInfinity(s.NoiseBlanker) || s.NoiseBlanker <= 0) throw new ArgumentException("The noise blanker takes a level above 0 dB, or NaN.");
        if (!(s.NoiseReduction is >= 0 and <= 1)) throw new ArgumentException("The noise reduction goes from 0 to 1.");
        if (!(s.LowCut >= 0) || !double.IsFinite(s.LowCut) || !(s.NotchWidth > 0) || !double.IsFinite(s.NotchWidth)) throw new ArgumentException("The low cut must not be below 0, and the notch wider than that.");
        if (s.Notches is null || s.Notches.Any(hz => !(hz > 0) || !double.IsFinite(hz))) throw new ArgumentException("The frequency of a notch must be above 0.");
        if (s.Equalizer is null || s.Equalizer.Any(b => !(b.Frequency > 0) || !double.IsFinite(b.Frequency) || !(b.Octaves is > 0 and <= 10) || !(Math.Abs(b.Gain) <= 60)))
            throw new ArgumentException("A band of the equalizer needs a frequency above 0, up to 10 octaves and up to 60 dB.");
        return s;
    }

    /// <summary>Demodulates a block of any size.</summary>
    /// <param name="iq">I and Q in turn, -1 to 1.</param>
    /// <returns>Sound, about -1 to 1: one channel, or two in turn. Those are left and right with <see cref="DemodMode.Wfm"/>, and I and Q with <see cref="DemodMode.Raw"/>. See <see cref="Channels"/>. It is overwritten by the next call.</returns>
    public ReadOnlySpan<float> Process(ReadOnlySpan<float> iq)
    {
        if (iq.Length % 2 != 0) throw new ArgumentException("IQ samples come in pairs.", nameof(iq));
        var s = _settings;
        if (_built is null || NeedsBuilding(_built, s)) Build(s);
        else if (Math.Abs(s.Offset - _built.Offset) >= 50e3) _multiplex?.Reset();
        _built = s;

        int count = iq.Length / 2;
        if (!double.IsNaN(s.NoiseBlanker))
        {
            Grow(ref _clean, iq.Length);
            _blanker.Process(iq, _clean, s.NoiseBlanker);
            iq = _clean.AsSpan(0, iq.Length);
        }
        Grow(ref _i, count);
        Grow(ref _q, count);
        Tune(iq, s.Offset);
        for (int n = 0; n < _stagesI.Length; n++)
        {
            // In place: the filter has its own copy, and puts out no more than comes in.
            int less = _stagesI[n].Process(_i.AsSpan(0, count), _i = Room(_i, count + 1));
            _stagesQ[n].Process(_q.AsSpan(0, count), _q = Room(_q, count + 1));
            count = less;
        }

        Grow(ref _a, count + 1); Grow(ref _b, count + 1); Grow(ref _c, count + 1); Grow(ref _d, count + 1);
        ReadOnlySpan<float> i = _i.AsSpan(0, count), q = _q.AsSpan(0, count);
        _reI.Process(i, _a);
        _imQ.Process(q, _b);
        _reQ.Process(q, _c);
        count = _imI.Process(i, _d);
        for (int n = 0; n < count; n++) (_i[n], _q[n]) = (_a[n] - _b[n], _c[n] + _d[n]);

        if (s.IsSideband) Notch(s, count);
        else _finder = null;

        Grow(ref _sound, count);
        Grow(ref _soundQ, count);
        Demodulate(s, count);
        Grow(ref _output, _resampler.MaxOutput(count));
        int made = _resampler.Process(_sound.AsSpan(0, count), _output);
        Channels = s.Channels;
        if (s.Mode is DemodMode.Raw or DemodMode.Wfm)
        {
            // Also when only one is wanted, so that stereo can come and go without a click.
            Grow(ref _outputQ, _output.Length);
            _resamplerQ.Process(_soundQ.AsSpan(0, count), _outputQ);
        }
        if (s.Mode != DemodMode.Raw)
        {
            double lowCut = s is { Mode: DemodMode.Nfm, ToneSquelch: not null } ? Math.Max(s.LowCut, 300) : s.LowCut;
            _tools.Process(_output.AsSpan(0, made), s.Mode == DemodMode.Wfm ? _outputQ.AsSpan(0, made) : default, s, lowCut, !s.IsSideband);
        }
        Volatile.Write(ref _notched, _finder?.Tones ?? (s.IsSideband || s.Mode == DemodMode.Raw ? [] : _tools.Tones));
        if (Channels == 1) return _output.AsSpan(0, made);

        Grow(ref _pairs, 2 * made);
        for (int n = 0; n < made; n++) (_pairs[2 * n], _pairs[2 * n + 1]) = (_output[n], _outputQ[n]);
        return _pairs.AsSpan(0, 2 * made);
    }

    /// <summary>Takes tones out of the sidebands, where each lies at its frequency on one side of the carrier or on both.</summary>
    private void Notch(ReceiverSettings s, int count)
    {
        if (!s.FindsTones) _finder = null;
        else (_finder ??= new(_channelRate)).Process(_i.AsSpan(0, count));
        double[] tones = _finder?.Tones ?? [];
        if (tones.Length == 0 && s.Notches.Count == 0 && _notch!.IsEmpty) return;
        _notch!.Set([.. s.Notches.Concat(tones).SelectMany<double, double>(hz => s.Mode switch
        {
            DemodMode.Usb or DemodMode.Digu => [hz],
            DemodMode.Lsb or DemodMode.Digl => [-hz],
            DemodMode.Cw => [hz - s.CwPitch],
            _ => [hz, -hz],
        }).Where(hz => Math.Abs(hz) < _channelRate / 2)]);
        _notch.Process(_i.AsSpan(0, count), _q.AsSpan(0, count), s.NotchWidth);
    }

    private static void Grow(ref float[] array, int count)
    {
        if (array.Length < count) array = new float[count + count / 4];
    }

    private static float[] Room(float[] array, int count)
    {
        if (array.Length < count) Array.Resize(ref array, count + count / 4);
        return array;
    }

    private static bool NeedsBuilding(ReceiverSettings a, ReceiverSettings b) =>
        a.Mode != b.Mode || a.FilterLow != b.FilterLow || a.FilterHigh != b.FilterHigh || a.AudioCutoff != b.AudioCutoff;

    private void Build(ReceiverSettings s)
    {
        double rateBefore = _channelRate;
        // The filter cannot be wider than what is received.
        double edge = _sampleRate * 0.49;
        double low = Math.Clamp(s.FilterLow, -edge, edge), high = Math.Clamp(s.FilterHigh, -edge, edge);
        if (high - low < 1) throw new InvalidOperationException($"The filter from {s.FilterLow} to {s.FilterHigh} Hz lies outside the {_sampleRate} Hz received.");
        double reach = Math.Max(Math.Abs(low), Math.Abs(high));

        // Lower the rate as far as the filter allows, by small steps, the cheap ones at the high rates.
        // FM sound needs room too: the discriminator makes harmonics.
        double least = Math.Max(reach * 2.5, s.Mode is DemodMode.Nfm or DemodMode.Wfm ? 2.5 * s.AudioCutoff : 8000);
        // Up to the RDS of a broadcast station, whatever the filter.
        if (s.Mode == DemodMode.Wfm) least = Math.Max(least, 150e3);
        var steps = new List<int>();
        int total = 1;
        for (int d = (int)Math.Min(_sampleRate / least, 1 << 20); d > 1; d--)
        {
            if (Split(d) is not { } parts) continue;
            (steps, total) = (parts, d);
            break;
        }
        var i = new List<Fir>();
        var q = new List<Fir>();
        double rate = _sampleRate;
        foreach (int step in steps)
        {
            double next = rate / step;
            // What folds back may land outside the channel, but not in it.
            double stop = next - reach;
            var taps = FirDesign.LowPass((reach + stop) / 2, stop - reach, rate);
            i.Add(new(taps, step));
            q.Add(new(taps, step));
            rate = next;
        }
        (_stagesI, _stagesQ, _channelRate) = ([.. i], [.. q], (double)_sampleRate / total);

        double width = high - low, middle = (low + high) / 2;
        var shape = FirDesign.LowPass(width / 2, Math.Clamp(width * (s.Mode is DemodMode.Digu or DemodMode.Digl ? 0.05 : 0.15), 60, _channelRate / 8), _channelRate, 70);
        float[] re = new float[shape.Length], im = new float[shape.Length];
        for (int n = 0; n < shape.Length; n++)
        {
            double angle = 2 * Math.PI * middle / _channelRate * (n - shape.Length / 2);
            (re[n], im[n]) = ((float)(shape[n] * Math.Cos(angle)), (float)(shape[n] * Math.Sin(angle)));
        }
        (_reI, _imQ, _reQ, _imI) = (new(re), new(im), new(re), new(im));

        double top = Math.Min(_channelRate, AudioRate) / 2, cutoff = Math.Min(s.Mode == DemodMode.Raw ? reach : s.AudioCutoff, top * 0.85);
        _resampler = new(_channelRate, AudioRate, cutoff, Math.Min(top, Math.Max(cutoff * 1.25, cutoff + 300)));
        _resamplerQ = new(_channelRate, AudioRate, cutoff, Math.Min(top, Math.Max(cutoff * 1.25, cutoff + 300)));
        (_lastI, _lastQ, _deEmphasis, _carrier, _envelope, _power, _gate) = (0, 0, 0, 0, 0, 0, 0);
        _deEmphasisRight = 0;
        _multiplex = s.Mode == DemodMode.Wfm ? new(_channelRate) : null;
        (_loopPhase, _loopStep, _strength, CarrierOffset) = (0, 0, 0, 0);
        if (_notch is null || rateBefore != _channelRate || _built?.Mode != s.Mode) (_notch, _finder) = (new(_channelRate), null);
        if (s.Mode != DemodMode.Nfm) _subTones = null;
        else if (_subTones is null || rateBefore != _channelRate) _subTones = new(_channelRate);
        // So that the first sample counts whole.
        _carrierWeight = double.PositiveInfinity;
    }

    /// <summary>A number as small factors, largest first; null if it has a large one.</summary>
    private List<int>? Split(int number)
    {
        var parts = new List<int>();
        foreach (int f in _factors) for (; number % f == 0; number /= f) parts.Add(f);
        parts.Reverse();
        return number == 1 ? parts : null;
    }

    /// <summary>Moves the tuned frequency to 0 Hz.</summary>
    private void Tune(ReadOnlySpan<float> iq, double offset)
    {
        double angle = -2 * Math.PI * offset / _sampleRate, stepRe = Math.Cos(angle), stepIm = Math.Sin(angle), re = _phaseRe, im = _phaseIm;
        for (int n = 0; n < iq.Length / 2; n++)
        {
            float i = iq[2 * n], q = iq[2 * n + 1], c = (float)re, s = (float)im;
            (_i[n], _q[n]) = (i * c - q * s, i * s + q * c);
            (re, im) = (re * stepRe - im * stepIm, re * stepIm + im * stepRe);
        }
        // Rounding would let the length creep.
        double length = Math.Sqrt(re * re + im * im);
        (_phaseRe, _phaseIm) = (re / length, im / length);
    }

    private double Rate(double milliseconds) => 1 - Math.Exp(-1000 / (milliseconds * _channelRate));

    private void Demodulate(ReceiverSettings s, int count)
    {
        double power = _power, smooth = Rate(10);
        double open = double.IsNaN(s.Squelch) ? 0 : Math.Pow(10, s.Squelch / 10), close = open / Math.Pow(10, 0.2);
        float ramp = (float)(1 / (0.005 * _channelRate)), discriminator = (float)(_channelRate / (2 * Math.PI * s.Deviation));
        float emphasis = s.DeEmphasis <= 0 ? 1 : (float)(1 - Math.Exp(-1e6 / (s.DeEmphasis * _channelRate)));
        double carrierRate = Rate(100), attack = Rate(2), decay = Rate(s.AgcDecay), least = 0.35 / Math.Pow(10, s.AgcMaxGain / 20);
        double pitch = s.Mode == DemodMode.Cw ? 2 * Math.PI * s.CwPitch / _channelRate : 0;
        // A loop of 40 Hz: slow enough to leave low notes alone, fast enough to catch a carrier hundreds of Hz away.
        const double reachHz = 1000;
        double loop = 2 * Math.PI * 40 / _channelRate, loopTurn = 2 * 0.707 * loop, loopPull = loop * loop, loopLimit = 2 * Math.PI * reachHz / _channelRate;
        float gain = (float)Math.Pow(10, s.Gain / 20);
        // By the tone as it was found up to the last block.
        bool isOpen = _levelOpen, meant = s.Mode != DemodMode.Nfm || s.ToneSquelch is null || s.ToneSquelch == _subTones!.Found;
        _multiplex?.Begin(count);

        for (int n = 0; n < count; n++)
        {
            float i = _i[n], q = _q[n], v;
            double p = i * i + q * q;
            power += (p - power) * smooth;
            isOpen = power >= (isOpen ? close : open);
            _gate = Math.Clamp(_gate + (isOpen && meant ? ramp : -ramp), 0, 1);

            switch (s.Mode)
            {
                case DemodMode.Wfm:
                    v = MathF.Atan2(q * _lastI - i * _lastQ, i * _lastI + q * _lastQ) * discriminator;
                    (_lastI, _lastQ) = (i, q);
                    // Limited here and not below: the parts above the sound are still in it, and go with the resampler.
                    var (left, right) = _multiplex!.Next(Math.Clamp(v, -1.6f, 1.6f), s.Stereo);
                    _deEmphasis += (left - _deEmphasis) * emphasis;
                    _deEmphasisRight += (right - _deEmphasisRight) * emphasis;
                    (_sound[n], _soundQ[n]) = (_deEmphasis * _gate, _deEmphasisRight * _gate);
                    continue;
                case DemodMode.Nfm:
                    v = MathF.Atan2(q * _lastI - i * _lastQ, i * _lastI + q * _lastQ) * discriminator;
                    (_lastI, _lastQ) = (i, q);
                    // The decoder of tones gets it as it was sent. This array is free by now.
                    _d[n] = v;
                    _deEmphasis += (v - _deEmphasis) * emphasis;
                    v = _deEmphasis;
                    break;
                case DemodMode.Am:
                    double length = Math.Sqrt(p);
                    // The mean of all there is at first, then of late: so it is right soon, and steady after.
                    _carrierWeight = double.IsPositiveInfinity(_carrierWeight) ? 1 : Math.Max(carrierRate, _carrierWeight / (1 + _carrierWeight));
                    _carrier += (length - _carrier) * _carrierWeight;
                    v = _carrier > 1e-9 ? (float)(length / _carrier - 1) : 0;
                    break;
                case DemodMode.Sam:
                    double cos = Math.Cos(_loopPhase), sin = Math.Sin(_loopPhase);
                    double along = i * cos + q * sin, across = q * cos - i * sin;
                    _carrierWeight = double.IsPositiveInfinity(_carrierWeight) ? 1 : Math.Max(carrierRate, _carrierWeight / (1 + _carrierWeight));
                    _carrier += (along - _carrier) * _carrierWeight;
                    _strength += (Math.Sqrt(p) - _strength) * _carrierWeight;
                    // Not the angle: that would jump by half a turn when a faded carrier is modulated below zero.
                    double error = _strength > 1e-9 ? Math.Clamp(across / _strength, -1, 1) : 0;
                    _loopStep = Math.Clamp(_loopStep + error * loopPull, -loopLimit, loopLimit);
                    _loopPhase = Math.IEEERemainder(_loopPhase + _loopStep + error * loopTurn, 2 * Math.PI);
                    // Against the whole signal, which is as strong as the carrier until that fades. Against a faded
                    // carrier alone, the sound would grow until it is cut off.
                    v = _strength > 1e-9 ? (float)((along - _carrier) / _strength) : 0;
                    break;
                case DemodMode.Raw:
                    // Not limited: a decoder can take more than a loudspeaker.
                    (_sound[n], _soundQ[n]) = (i * gain * _gate, q * gain * _gate);
                    continue;
                default:
                    v = i;
                    if (pitch != 0)
                    {
                        v = (float)(i * Math.Cos(_pitchPhase) - q * Math.Sin(_pitchPhase));
                        _pitchPhase += pitch;
                        if (_pitchPhase > Math.PI) _pitchPhase -= 2 * Math.PI;
                    }
                    if (!s.Agc) v *= gain;
                    else
                    {
                        double size = Math.Sqrt(p);
                        _envelope += (size - _envelope) * (size > _envelope ? attack : decay);
                        v *= (float)(0.35 / Math.Max(_envelope, least));
                    }
                    break;
            }
            // A sudden signal gets past the automatic volume, and noise swings FM as far as it goes. SAM without any
            // carrier left reaches half of pi, whole.
            _sound[n] = Math.Clamp(v, -1.6f, 1.6f) * _gate;
        }
        Volatile.Write(ref _power, power);
        _levelOpen = isOpen;
        SquelchOpen = isOpen && meant;
        _subTones?.Process(_d.AsSpan(0, count), s.Deviation);
        _multiplex?.End();
        IsStereo = _multiplex?.PilotFound ?? false;
        Volatile.Write(ref _rds, _multiplex?.Rds ?? RdsData.None);
        if (s.Mode == DemodMode.Sam) CarrierOffset = _loopStep * _channelRate / (2 * Math.PI);
    }
}
