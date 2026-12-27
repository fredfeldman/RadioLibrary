using System.Numerics;
using System.Runtime.InteropServices;

namespace RadioLibrary.Dsp;

/// <summary>
/// Splits a wide stream of IQ samples into narrow ones, one for each signal, so that many <see cref="Receiver"/>s can run at once.
/// </summary>
/// <remarks>
/// The work at the full rate is done once for all, and each channel adds little. A single receiver takes the wide samples itself.
/// Give the samples from one thread. Channels may be added, moved and removed from any other, which counts from the next block.
/// </remarks>
public sealed class Channelizer
{
    // From here on, all channels of the grid at once by an FFT take less time than each by itself, as measured.
    private const int ManyChannels = 12;

    private readonly object _lock = new();
    private readonly int _hop;                      // samples in for each one out
    private readonly int _size;                     // channels of the grid
    private readonly float[] _taps;                 // a multiple of _size, in the order in which the samples lie
    private readonly FastFft _fft;
    private readonly float[] _foldI, _foldQ;
    private float[] _i, _q;
    private int _count, _skip;
    private volatile Channel[] _channels = [];

    /// <param name="sampleRate">Of the IQ samples, in Hz.</param>
    /// <param name="bandwidth">In Hz, how wide the widest signal is, such as 16 000 for NFM. At most a fifth of the sample rate.</param>
    public Channelizer(int sampleRate, double bandwidth)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 16000);
        if (!(bandwidth > 0) || bandwidth > sampleRate / 5.0) throw new ArgumentOutOfRangeException(nameof(bandwidth), "Above 0, and at most a fifth of the sample rate.");
        (SampleRate, Bandwidth) = (sampleRate, bandwidth);

        // Sound of up to 4 kHz needs some rate too, however narrow the signal is.
        double half = Math.Max(bandwidth / 2, 1600), least = Math.Max(5 * half, 8000);
        int most = (int)(sampleRate / least);
        // A whole number of samples a second, if there is one near.
        _hop = Enumerable.Range(1, most).Where(d => sampleRate % d == 0 && d >= 0.6 * most).DefaultIfEmpty(most).Max();
        ChannelRate = (int)Math.Round((double)sampleRate / _hop);

        // The channels of the grid lie no further apart than half a signal is wide, and each signal takes the nearest one.
        _size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(_hop, Math.Ceiling(sampleRate / half)));
        double pass = half + sampleRate / (2.0 * _size), rate = (double)sampleRate / _hop;
        // What folds back may land beside the signal, but not in it.
        var taps = FirDesign.LowPass(rate / 2, rate - 2 * pass, sampleRate);
        _taps = new float[(taps.Length + _size - 1) / _size * _size];
        Array.Reverse(taps);
        taps.CopyTo(_taps, 0);
        Middle = taps.Length / 2;

        (_fft, _foldI, _foldQ) = (new(_size), new float[_size], new float[_size]);
        (_i, _q, _count) = (new float[_taps.Length + 4096], new float[_taps.Length + 4096], _taps.Length - 1);
    }

    /// <summary>Of what goes in, in Hz.</summary>
    public int SampleRate { get; }

    /// <summary>In Hz. Within this, around its offset, a channel has the signal as it was. Beyond, others may be mixed in.</summary>
    public double Bandwidth { get; }

    /// <summary>Of what comes out, in Hz. It is what each <see cref="Receiver"/> needs to know.</summary>
    /// <remarks>Rounded, if the sample rate has no suitable divisor: by less than 0.01 %.</remarks>
    public int ChannelRate { get; }

    /// <summary>All that were added.</summary>
    public IReadOnlyList<Channel> Channels => _channels;

    /// <summary>In samples, how far behind the newest one the middle of the filter lies.</summary>
    private int Middle { get; }

    /// <summary>Adds a channel.</summary>
    /// <param name="offset">In Hz from the middle of the wide samples, where the middle of the signal is.</param>
    public Channel Add(double offset)
    {
        var channel = new Channel(this, offset);
        lock (_lock) _channels = [.. _channels, channel];
        return channel;
    }

    /// <returns>False if it was not there.</returns>
    public bool Remove(Channel channel)
    {
        lock (_lock)
        {
            int before = _channels.Length;
            _channels = [.. _channels.Where(c => c != channel)];
            return _channels.Length < before;
        }
    }

    /// <summary>Takes a block of any size. Then each channel has its <see cref="Channel.Samples"/>.</summary>
    /// <param name="iq">I and Q in turn, -1 to 1.</param>
    public void Process(ReadOnlySpan<float> iq)
    {
        if (iq.Length % 2 != 0) throw new ArgumentException("IQ samples come in pairs.", nameof(iq));
        int input = iq.Length / 2;
        if (_count + input > _i.Length)
        {
            Array.Resize(ref _i, 2 * (_count + input));
            Array.Resize(ref _q, _i.Length);
        }
        for (int n = 0; n < input; n++) (_i[_count + n], _q[_count + n]) = (iq[2 * n], iq[2 * n + 1]);
        _count += input;

        var channels = _channels;
        foreach (var channel in channels) channel.Begin(input / _hop + 1);
        bool many = channels.Length >= ManyChannels;
        int at = _skip;
        for (; at + _taps.Length <= _count; at += _hop)
        {
            if (channels.Length == 0) continue;
            Fold(_i.AsSpan(at, _taps.Length), _foldI);
            Fold(_q.AsSpan(at, _taps.Length), _foldQ);
            if (!many)
            {
                foreach (var channel in channels) channel.Take(_foldI, _foldQ);
                continue;
            }
            _fft.Transform(_foldI, _foldQ);
            foreach (var channel in channels) channel.TakeBin(_foldI, _foldQ);
        }
        int keep = Math.Min(at, _count);
        _i.AsSpan(keep, _count - keep).CopyTo(_i);
        _q.AsSpan(keep, _count - keep).CopyTo(_q);
        (_count, _skip) = (_count - keep, at - keep);
    }

    /// <summary>Weighs the samples and lays them over each other in pieces as long as the grid: its channels lose nothing by that.</summary>
    private void Fold(ReadOnlySpan<float> samples, float[] fold)
    {
        Array.Clear(fold);
        var sum = MemoryMarshal.Cast<float, Vector<float>>(fold.AsSpan());
        for (int from = 0; from < _taps.Length; from += _size)
        {
            var a = MemoryMarshal.Cast<float, Vector<float>>(samples.Slice(from, _size));
            var b = MemoryMarshal.Cast<float, Vector<float>>(_taps.AsSpan(from, _size));
            for (int v = 0; v < sum.Length; v++) sum[v] += a[v] * b[v];
            for (int n = sum.Length * Vector<float>.Count; n < _size; n++) fold[n] += samples[from + n] * _taps[from + n];
        }
    }

    /// <summary>One signal out of the wide stream.</summary>
    public sealed class Channel
    {
        private readonly Channelizer _owner;
        private double _offset, _tuned = double.NaN;
        // Which channel of the grid, and what turns its samples to 0 Hz
        private int _bin;
        private float[] _cos = [], _sin = [];
        private Complex _now = 1, _step = 1, _turn = 1;
        private bool _silent;
        private float[] _samples = [];
        private int _made;

        internal Channel(Channelizer owner, double offset) => (_owner, Offset) = (owner, offset);

        /// <summary>In Hz from the middle of the wide samples, where the middle of the signal is. Beyond their ends there is silence. Change it at any time.</summary>
        public double Offset
        {
            get => Volatile.Read(ref _offset);
            set
            {
                if (!double.IsFinite(value)) throw new ArgumentException("The offset must be a number.");
                Volatile.Write(ref _offset, value);
            }
        }

        /// <summary>
        /// Of the last block: I and Q in turn, at <see cref="ChannelRate"/>, with the signal at 0 Hz. For a <see cref="Receiver"/> with
        /// an <see cref="ReceiverSettings.Offset"/> of 0. Valid until the next call of <see cref="Process"/>. Each channel may be read by another thread.
        /// </summary>
        public ReadOnlySpan<float> Samples => _samples.AsSpan(0, _made);

        internal void Begin(int room)
        {
            _made = 0;
            if (_samples.Length < 2 * room) _samples = new float[2 * room + room / 2];
            // Rounding makes it longer or shorter, very slowly.
            _now /= _now.Magnitude;
            double offset = Offset;
            if (offset == _tuned) return;
            _tuned = offset;
            double rate = _owner.SampleRate;
            int size = _owner._size, grid = (int)Math.Round(Math.Clamp(offset / rate, -0.5, 0.5) * size), bin = (grid + size) % size;
            _silent = Math.Abs(offset) > rate / 2;
            _step = Complex.FromPolarCoordinates(1, -2 * Math.PI * Math.IEEERemainder(offset / rate * _owner._hop, 1));
            // Counted from the middle of the filter, so that nothing jumps when it moves on to the next one of the grid.
            _turn = Complex.FromPolarCoordinates(1, 2 * Math.PI * ((long)bin * _owner.Middle % size) / size);
            if (_cos.Length > 0 && bin == _bin) return;
            _bin = bin;
            (_cos, _sin) = (new float[size], new float[size]);
            for (int n = 0; n < size; n++)
            {
                double angle = 2 * Math.PI * ((long)bin * n % size) / size;
                (_cos[n], _sin[n]) = ((float)Math.Cos(angle), (float)Math.Sin(angle));
            }
        }

        internal void Take(float[] i, float[] q) =>
            Add(new(Fir.Dot(i, _cos) + Fir.Dot(q, _sin), Fir.Dot(q, _cos) - Fir.Dot(i, _sin)));

        /// <summary>After the FFT.</summary>
        internal void TakeBin(float[] i, float[] q) => Add(new(i[_bin], q[_bin]));

        private void Add(Complex z)
        {
            z = _silent ? 0 : z * _turn * _now;
            _now *= _step;
            (_samples[_made], _samples[_made + 1]) = ((float)z.Real, (float)z.Imaginary);
            _made += 2;
        }
    }
}
