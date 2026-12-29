using System.Buffers.Binary;
using System.Net.Sockets;

namespace RadioLibrary.Radio;

/// <summary>An RTL-SDR on this or another computer, where the program <c>rtl_tcp</c> runs.</summary>
/// <param name="host">127.0.0.1 for this computer.</param>
public sealed class RtlTcpSource(string host = "127.0.0.1", int port = 1234) : IqSource
{
    /// <summary>In ms. The tests have a longer one, for computers that stand still at times.</summary>
    internal int Timeout { get; init; } = 5000;

    private readonly object _sending = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private byte[] _bytes = [];
    private float[] _iq = [];
    private int _rate = 1_024_000, _correction;
    private double _center = 100e6;
    private double? _gain;
    private bool _biasTee;

    public override string Name => $"RTL-SDR at {host}:{port}";

    /// <summary>225001 to 300000 or 900001 to 3200000. Above 2400000 most lose samples.</summary>
    public override int SampleRate
    {
        get => _rate;
        set
        {
            if (value is not (> 225000 and <= 300000 or > 900000 and <= 3200000)) throw new ArgumentOutOfRangeException(nameof(value), "225001 to 300000, or 900001 to 3200000.");
            if (IsRunning) throw new InvalidOperationException("Stop it first.");
            _rate = value;
        }
    }

    public override double CenterFrequency
    {
        get => Volatile.Read(ref _center);
        set
        {
            if (!(value is >= 0 and <= uint.MaxValue)) throw new ArgumentOutOfRangeException(nameof(value));
            Volatile.Write(ref _center, value);
            Send(1, (uint)Math.Round(value));
        }
    }

    /// <summary>In dB, up to about 50. Null leaves it to the tuner.</summary>
    public double? Gain
    {
        get => _gain;
        set { _gain = value; SendGain(); }
    }

    /// <summary>In parts per million, how far the crystal is off.</summary>
    public int FrequencyCorrection { get => _correction; set { _correction = value; Send(5, (uint)value); } }

    /// <summary>Puts 4.5 V on the antenna, for an amplifier there. Not for an antenna that is a short circuit.</summary>
    public bool BiasTee { get => _biasTee; set { _biasTee = value; Send(0x0E, value ? 1u : 0); } }

    private void SendGain()
    {
        Send(3, _gain is null ? 0u : 1);
        if (_gain is { } gain) Send(4, (uint)(int)Math.Round(gain * 10));
    }

    private void Send(byte command, uint value)
    {
        lock (_sending)
        {
            if (_stream is null) return;
            Span<byte> bytes = stackalloc byte[5];
            bytes[0] = command;
            BinaryPrimitives.WriteUInt32BigEndian(bytes[1..], value);
            try { _stream.Write(bytes); }
            // The thread that reads will tell.
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
    }

    private protected override void Open(CancellationToken stop)
    {
        var client = _client = new TcpClient { ReceiveBufferSize = 1 << 20, ReceiveTimeout = Timeout, SendTimeout = Timeout, NoDelay = true };
        try
        {
            if (!client.ConnectAsync(host, port).Wait(Timeout)) throw new RadioException($"No answer from {host}:{port}.");
            var stream = client.GetStream();
            var greeting = new byte[12];
            stream.ReadExactly(greeting);
            if (!greeting.AsSpan(0, 4).SequenceEqual("RTL0"u8)) throw new RadioException($"What answers at {host}:{port} is not rtl_tcp.");
            lock (_sending) _stream = stream;
        }
        catch (Exception e) when (e is IOException or AggregateException or SocketException)
        {
            throw new RadioException($"rtl_tcp does not answer at {host}:{port}: {e.GetBaseException().Message}", e);
        }
        Send(2, (uint)_rate);
        Send(5, (uint)_correction);
        SendGain();
        if (_biasTee) Send(0x0E, 1);
        Send(1, (uint)Math.Round(CenterFrequency));
        int pairs = Math.Max(256, _rate / 30);
        (_bytes, _iq) = (new byte[pairs * 2], new float[pairs * 2]);
    }

    private protected override bool Read(CancellationToken stop)
    {
        double center = CenterFrequency;
        // Closed from the other thread, so that Stop does not wait for a server that sends nothing.
        using var closing = stop.Register(() => _client?.Close());
        try { _stream!.ReadExactly(_bytes); }
        catch (Exception) when (stop.IsCancellationRequested) { return false; }
        catch (EndOfStreamException e) { throw new RadioException("rtl_tcp has closed the connection.", e); }
        catch (IOException e) { throw new RadioException("No more samples from rtl_tcp: " + e.GetBaseException().Message, e); }
        IqConvert.ToFloat(_bytes, IqFormat.Cu8, _iq);
        Emit(_iq, center, _rate);
        return true;
    }

    private protected override void Close()
    {
        lock (_sending) _stream = null;
        _client?.Dispose();
        _client = null;
    }
}
