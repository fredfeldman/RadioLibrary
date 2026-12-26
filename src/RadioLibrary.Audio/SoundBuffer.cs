namespace RadioLibrary.Audio;

/// <summary>
/// Sound between the receiver, which writes blocks when it has them, and the device, which reads at its own pace. Stereo.
/// </summary>
/// <remarks>
/// The clocks of a radio and a sound card are never quite the same, so in time the buffer would run full or empty. It plays
/// up to half a percent faster or slower to stay in the middle, which is too little to hear.
/// </remarks>
internal sealed class SoundBuffer
{
    private const double MostStretch = 0.005;
    private const int FadeFrames = 240;

    private readonly object _lock = new();
    private readonly float[] _ring;
    private readonly int _frames, _target;
    private long _written;
    private double _read;           // in frames, as _written
    private double _fill;           // smoothed
    private bool _playing, _correcting;
    private float _gain, _fade;
    private float _lastLeft, _lastRight;

    /// <param name="latency">In frames, how much waits to be played.</param>
    public SoundBuffer(int latency)
    {
        _target = Math.Max(latency, 64);
        _frames = _target * 4;
        _ring = new float[_frames * 2];
    }

    /// <summary>From 0 to 1, or more.</summary>
    public float Volume { get; set; } = 1;

    /// <summary>In frames.</summary>
    public double Waiting { get { lock (_lock) return _written - _read; } }

    /// <summary>How often the sound broke off, because it came too slowly.</summary>
    public long Gaps { get; private set; }

    /// <summary>How often sound was thrown away, because it came too fast.</summary>
    public long Skips { get; private set; }

    public void Write(ReadOnlySpan<float> samples, int channels)
    {
        lock (_lock)
        {
            int frames = samples.Length / channels;
            // More than fits: only the end matters.
            if (frames > _frames - 4) samples = samples[((frames - (_frames - 4)) * channels)..];
            frames = Math.Min(frames, _frames - 4);
            if (_written + frames - _read > _frames - 4)
            {
                _read = _written + frames - Math.Max(_target, frames);
                (_fill, _fade) = (_target, 0);
                Skips++;
            }
            for (int i = 0; i < frames; i++)
            {
                float left = samples[i * channels], right = channels > 1 ? samples[i * channels + 1] : left;
                int at = (int)(_written++ % _frames) * 2;
                (_ring[at], _ring[at + 1]) = (float.IsFinite(left) ? left : 0, float.IsFinite(right) ? right : 0);
            }
        }
    }

    public void Clear()
    {
        lock (_lock) (_read, _playing, _fade) = (_written, false, 0);
    }

    /// <summary>Fills the whole span: with silence, if there is no sound.</summary>
    public void Read(Span<float> output)
    {
        lock (_lock)
        {
            int frames = output.Length / 2;
            for (int i = 0; i < frames; i++)
            {
                // The curve below looks two frames ahead.
                double waiting = _written - _read;
                if (!_playing && waiting >= _target) (_playing, _fill, _correcting, _fade) = (true, waiting, false, 0);
                if (_playing && waiting < 3) { _playing = false; Gaps++; }

                // Volume and pauses change over a few milliseconds, or they click.
                _gain += Math.Clamp(Volume - _gain, -1f / FadeFrames, 1f / FadeFrames);
                float left, right;
                if (_playing)
                {
                    _fade = Math.Min(1, _fade + 1f / FadeFrames);
                    (_lastLeft, _lastRight) = Frame();
                    (left, right) = (_lastLeft * _fade, _lastRight * _fade);
                    _read += Speed(waiting);
                }
                else
                {
                    _fade = Math.Max(0, _fade - 1f / FadeFrames);
                    (left, right) = (_lastLeft * _fade, _lastRight * _fade);
                }
                output[2 * i] = Math.Clamp(left * _gain, -1, 1);
                output[2 * i + 1] = Math.Clamp(right * _gain, -1, 1);
            }
            if (output.Length % 2 == 1) output[^1] = 0;
        }
    }

    private double Speed(double waiting)
    {
        // Blocks come and go; only the average over a second or so says anything.
        _fill += (waiting - _fill) / 48000;
        double off = (_fill - _target) / _target;
        if (Math.Abs(off) > 0.5) _correcting = true;
        else if (Math.Abs(off) < 0.05) _correcting = false;
        return _correcting ? 1 + Math.Clamp(off * MostStretch * 2, -MostStretch, MostStretch) : 1;
    }

    private (float, float) Frame()
    {
        long at = (long)_read;
        float t = (float)(_read - at);
        int i1 = (int)(at % _frames) * 2;
        if (t == 0) return (_ring[i1], _ring[i1 + 1]);

        // The curve of Catmull and Rom through the four frames around.
        int i0 = (int)(Math.Max(at - 1, 0) % _frames) * 2, i2 = (int)((at + 1) % _frames) * 2, i3 = (int)((at + 2) % _frames) * 2;
        float a = t * (-0.5f + t * (1 - 0.5f * t)), b = 1 + t * t * (-2.5f + 1.5f * t), c = t * (0.5f + t * (2 - 1.5f * t)), d = t * t * (-0.5f + 0.5f * t);
        return (a * _ring[i0] + b * _ring[i1] + c * _ring[i2] + d * _ring[i3],
            a * _ring[i0 + 1] + b * _ring[i1 + 1] + c * _ring[i2 + 1] + d * _ring[i3 + 1]);
    }
}
