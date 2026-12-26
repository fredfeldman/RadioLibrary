namespace RadioLibrary.Dsp;

/// <summary>
/// Reads packet radio that is sent by two tones, such as APRS on 144.8 MHz (144.39 in America). Feed it with the sound of
/// <see cref="DemodMode.Nfm"/>, one channel.
/// </summary>
/// <remarks>Use it from one thread. <see cref="AprsPacket"/> tells what a packet says.</remarks>
public sealed class PacketDecoder
{
    /// <summary>One guess of how much louder one of the tones comes, with a clock and a frame of its own.</summary>
    private sealed class Slicer(double gain)
    {
        public readonly double Gain = gain;
        public double Clock;
        public bool Was, Last;
        public int Ones, Bit;
        public bool Inside;
        public byte Now;
        public readonly List<byte> Bytes = [];
    }

    // Transmitters and receivers make high tones louder or softer, each in its own way.
    private readonly Slicer[] _slicers = [new(0.5), new(1), new(2)];
    private readonly ToneWindow _mark, _space;
    private readonly double _step;
    private readonly int _rate;
    private long _now, _lastTime = long.MinValue / 2;
    private byte[] _last = [];

    /// <param name="baud">1200 on VHF and UHF, with tones of 1200 and 2200 Hz. Below 30 MHz it is 300, with a shift of 200 Hz.</param>
    public PacketDecoder(int sampleRate, double baud = 1200, double mark = 1200, double space = 2200)
    {
        if (!(baud is >= 50 and <= 2400) || sampleRate < 6 * baud) throw new ArgumentOutOfRangeException(nameof(baud));
        if (!(mark > 0) || !(space > 0) || Math.Max(mark, space) >= sampleRate / 2.0) throw new ArgumentOutOfRangeException(nameof(mark));
        int length = (int)Math.Round(sampleRate / baud);
        (_mark, _space, _step, _rate) = (new(mark, length, sampleRate), new(space, length, sampleRate), baud / sampleRate, sampleRate);
    }

    /// <summary>Takes sound, in blocks of any size.</summary>
    /// <returns>The packets that ended in it, all with a right check sum.</returns>
    public IReadOnlyList<Ax25Frame> Process(ReadOnlySpan<float> sound)
    {
        List<Ax25Frame>? frames = null;
        foreach (float s in sound)
        {
            float v = float.IsFinite(s) ? s : 0;
            double mark = _mark.Next(v), space = _space.Next(v);
            _now++;
            foreach (var slicer in _slicers)
            {
                bool high = mark > space * slicer.Gain;
                double before = slicer.Clock;
                slicer.Clock += _step;
                if (high != slicer.Was)
                {
                    slicer.Was = high;
                    // The tone changes between two bits: there the clock should be at a whole number.
                    slicer.Clock -= (slicer.Clock - Math.Round(slicer.Clock)) * 0.3;
                }
                if (before < 0.5 && slicer.Clock >= 0.5 && Bit(slicer, high) is { } frame) (frames ??= []).Add(frame);
                if (slicer.Clock >= 1) slicer.Clock -= 1;
            }
        }
        return frames ?? (IReadOnlyList<Ax25Frame>)[];
    }

    private Ax25Frame? Bit(Slicer s, bool high)
    {
        // A 1 is no change.
        bool one = high == s.Last;
        s.Last = high;
        if (one)
        {
            // Six in a row are a part of a flag, and seven of nothing at all.
            if (++s.Ones > 6) s.Inside = false;
        }
        else
        {
            int ones = s.Ones;
            s.Ones = 0;
            if (ones == 6)
            {
                // The flag has come into the last byte already, but for this bit.
                var frame = s.Inside && s.Bit == 7 ? Finish(s.Bytes) : null;
                (s.Inside, s.Bit, s.Now) = (true, 0, 0);
                s.Bytes.Clear();
                return frame;
            }
            // Put in by the transmitter, so that no flag comes inside
            if (ones == 5) return null;
        }
        if (!s.Inside) return null;
        s.Now = (byte)(s.Now >> 1 | (one ? 0x80 : 0));
        if (++s.Bit < 8) return null;
        s.Bytes.Add(s.Now);
        s.Bit = 0;
        if (s.Bytes.Count > 1100) s.Inside = false;
        return null;
    }

    private Ax25Frame? Finish(List<byte> list)
    {
        if (list.Count < 17) return null;
        byte[] bytes = [.. list];
        if (Ax25Frame.Check(bytes.AsSpan(0, bytes.Length - 2)) != (bytes[^2] | bytes[^1] << 8)) return null;
        // Another slicer has read the same a moment ago.
        if (_now - _lastTime < _rate / 20 && bytes.AsSpan().SequenceEqual(_last)) return null;
        (_last, _lastTime) = (bytes, _now);
        return Ax25Frame.FromBytes(bytes.AsSpan(0, bytes.Length - 2));
    }
}
