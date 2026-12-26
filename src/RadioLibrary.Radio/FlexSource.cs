using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RadioLibrary.Radio;

/// <summary>A FlexRadio that announces itself in the network.</summary>
/// <param name="Status">Available, or In_Use.</param>
public sealed record FlexRadio(string Model, string Nickname, string Serial, string Version, string Status, IPAddress Address, int Port)
{
    public override string ToString() => $"{Model} {Nickname}".TrimEnd();
}

/// <summary>
/// IQ samples of a FlexRadio of the 6000 or 8000 series, over the network and without SmartSDR (DAX IQ).
/// </summary>
/// <remarks>
/// It takes one of the panadapters of the radio, and one of its places for stations, as SmartSDR does. It only receives.
/// </remarks>
/// <param name="host">Its address, or that of a <see cref="FlexRadio"/>.</param>
/// <param name="channel">The DAX IQ channel, from 1. One that another program does not use.</param>
public sealed class FlexSource(string host, int port = FlexSource.CommandPort, int channel = 1) : IqSource
{
    public const int CommandPort = 4992;
    private const int HeaderSize = 28;
    private const int Timeout = 5000;

    private readonly BlockingCollection<byte[]> _packets = new(256);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<(uint Code, string Text)>> _replies = new();
    private readonly object _sending = new();
    private TcpClient? _client;
    private UdpClient? _udp;
    private Timer? _keepAlive;
    private uint _handle, _panadapter, _streamId;
    private int _sequence, _rate = 192000, _last = -1;
    private double _center = 14.1e6;
    private volatile Exception? _lost;
    private float[] _iq = [];

    public FlexSource(FlexRadio radio, int channel = 1) : this(radio.Address.ToString(), radio.Port, channel) => _name = radio.ToString();

    private readonly string _name = $"FlexRadio at {host}";
    public override string Name => _name;

    /// <summary>Listens for the radios in this network, which say hello every second.</summary>
    public static async Task<IReadOnlyList<FlexRadio>> FindAsync(TimeSpan time, CancellationToken cancellation = default)
    {
        using var udp = new UdpClient { ExclusiveAddressUse = false };
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, CommandPort));
        var found = new Dictionary<string, FlexRadio>();
        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        end.CancelAfter(time);
        try
        {
            while (true)
            {
                var packet = await udp.ReceiveAsync(end.Token).ConfigureAwait(false);
                if (ParseDiscovery(packet.Buffer, packet.RemoteEndPoint.Address) is { } radio) found[radio.Serial] = radio;
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
        return [.. found.Values];
    }

    internal static FlexRadio? ParseDiscovery(byte[] packet, IPAddress from)
    {
        if (packet.Length <= HeaderSize || BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(12)) != 0x534CFFFF) return null;
        var values = Values(Encoding.UTF8.GetString(packet, HeaderSize, packet.Length - HeaderSize).TrimEnd('\0'));
        string Get(string key) => values.GetValueOrDefault(key, "").Replace('_', ' ').Trim();
        if (Get("model") == "") return null;
        return new(Get("model"), Get("nickname"), Get("serial"), Get("version"), values.GetValueOrDefault("status", ""),
            IPAddress.TryParse(Get("ip"), out var address) ? address : from, int.TryParse(Get("port"), out int port) ? port : CommandPort);
    }

    private static Dictionary<string, string> Values(string text)
    {
        var values = new Dictionary<string, string>();
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (word.IndexOf('=') is > 0 and var at) values[word[..at]] = word[(at + 1)..];
        return values;
    }

    /// <summary>24000, 48000, 96000 or 192000. Some models give less than asked for; then this tells what comes.</summary>
    public override int SampleRate
    {
        get => _rate;
        set
        {
            if (value is not (24000 or 48000 or 96000 or 192000)) throw new ArgumentOutOfRangeException(nameof(value), "24000, 48000, 96000 or 192000.");
            if (IsRunning) throw new InvalidOperationException("Stop it first.");
            _rate = value;
        }
    }

    public override double CenterFrequency
    {
        get => Volatile.Read(ref _center);
        set
        {
            if (!(value is > 0 and < 1e12)) throw new ArgumentOutOfRangeException(nameof(value));
            Volatile.Write(ref _center, value);
            if (_panadapter != 0) Send(Center());
        }
    }

    /// <summary>How many packets were lost on the way.</summary>
    public long LostPackets { get; private set; }

    private string Center() => string.Create(CultureInfo.InvariantCulture, $"display pan set 0x{_panadapter:X} center={CenterFrequency / 1e6:0.000000}");

    // ── Commands ──

    private int Send(string command, TaskCompletionSource<(uint, string)>? reply = null)
    {
        lock (_sending)
        {
            int number = ++_sequence;
            if (reply is not null) _replies[number] = reply;
            try { _client?.GetStream().Write(Encoding.ASCII.GetBytes($"C{number}|{command}\n")); }
            // The thread that reads will tell.
            catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { }
            return number;
        }
    }

    private string Ask(string command, string what, CancellationToken stop)
    {
        var reply = new TaskCompletionSource<(uint Code, string Text)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int number = Send(command, reply);
        try
        {
            if (!reply.Task.Wait(Timeout, stop)) throw new RadioException($"{Name} does not answer.");
            var (code, text) = reply.Task.Result;
            // Codes from 0x10000000 to 0x3... are only remarks.
            if (code != 0 && code >> 28 >= 4) throw new RadioException($"{Name} {what}: error {code:X8} {text}".TrimEnd());
            return text;
        }
        finally { _replies.TryRemove(number, out _); }
    }

    private static uint Id(string text) => uint.TryParse(text.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id)
        ? id : throw new RadioException("The radio gave an answer that makes no sense: " + text);

    private protected override void Open(CancellationToken stop)
    {
        (_lost, _last) = (null, -1);
        while (_packets.TryTake(out _)) { }
        // The samples come by IPv4 only.
        _client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try { if (!_client.ConnectAsync(host, port).Wait(Timeout, stop)) throw new RadioException($"No answer from {host}:{port}."); }
        catch (AggregateException e) { throw new RadioException($"No connection to {host}:{port}: {e.GetBaseException().Message}", e); }

        var greeted = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = _client;
        new Thread(() => ReadLines(client, greeted)) { IsBackground = true, Name = "FlexRadio commands" }.Start();
        try { if (!greeted.Task.Wait(Timeout, stop)) throw new RadioException($"What answers at {host}:{port} is no FlexRadio."); }
        catch (AggregateException e) { throw e.GetBaseException(); }
        _handle = greeted.Task.Result;

        _udp = new UdpClient(new IPEndPoint(((IPEndPoint)client.Client.LocalEndPoint!).Address, 0));
        _udp.Client.ReceiveBufferSize = 1 << 20;
        var udp = _udp;
        new Thread(() => ReadPackets(udp)) { IsBackground = true, Name = "FlexRadio samples", Priority = ThreadPriority.AboveNormal }.Start();

        Ask("client program RadioLibrary", "refuses the program", stop);
        // A panadapter of its own, and not one that a user has left.
        Ask("client start_persistence off", "refuses", stop);
        Ask("client gui", "has no place for another station", stop);
        Ask($"client udpport {((IPEndPoint)_udp.Client.LocalEndPoint!).Port}", "refuses the port", stop);
        _panadapter = Id(Ask("display panafall create x=100 y=100", "has no free panadapter", stop).Split(',')[0]);
        // The picture is not used.
        Send($"display pan set 0x{_panadapter:X} fps=1 bandwidth=0.200000 autocenter=0");
        Ask(Center(), "cannot be tuned", stop);
        Ask($"display pan set 0x{_panadapter:X} daxiq_channel={channel}", $"has no DAX IQ channel {channel}", stop);
        _streamId = Id(Ask($"stream create type=dax_iq daxiq_channel={channel}", "gives no samples", stop));
        // Refused by the smaller models, which go on with less.
        Send($"stream set 0x{_streamId:X} daxiq_rate={_rate}");
        Send("keepalive enable");
        _keepAlive = new Timer(_ => Send("ping"), null, 1000, 1000);
    }

    private void ReadLines(TcpClient client, TaskCompletionSource<uint> greeted)
    {
        try
        {
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith('H') && uint.TryParse(line.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint handle)) greeted.TrySetResult(handle);
                else if (line.StartsWith('R'))
                {
                    var parts = line[1..].Split('|', 3);
                    if (parts.Length >= 2 && int.TryParse(parts[0], out int number) && _replies.TryRemove(number, out var reply)
                        && uint.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint code))
                        reply.TrySetResult((code, parts.Length > 2 ? parts[2] : ""));
                }
            }
            throw new IOException("it has closed the connection");
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            var lost = new RadioException($"The connection to {Name} is lost: {e.Message}", e);
            greeted.TrySetException(lost);
            if (client == _client) _lost = lost;
        }
    }

    // ── Samples ──

    private void ReadPackets(UdpClient udp)
    {
        var any = new IPEndPoint(IPAddress.Any, 0);
        while (true)
            try
            {
                var packet = udp.Receive(ref any);
                // Too slow: the newest is lost, and counted by its number.
                if (IsSamples(packet)) _packets.TryAdd(packet);
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (udp.Client is null || udp != _udp) return; }
    }

    private bool IsSamples(byte[] packet) =>
        packet.Length > HeaderSize && BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4)) == _streamId && RateOf(packet) != 0;

    /// <summary>The kind of packet tells the rate, also when the radio refuses the one asked for.</summary>
    internal static int RateOf(byte[] packet) => BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(12)) switch
    {
        0x534C02E3 => 24000, 0x534C02E4 => 48000, 0x534C02E5 => 96000, 0x534C02E6 => 192000, _ => 0,
    };

    private protected override bool Read(CancellationToken stop)
    {
        double center = CenterFrequency;
        int have = 0, rate = 0;
        long began = Stopwatch.GetTimestamp();
        // Some packets together, for 30 blocks a second
        while (have == 0 || have < rate / 30 * 2)
        {
            if (_lost is { } lost) throw lost;
            if (!_packets.TryTake(out var packet, 100, stop))
            {
                if (Stopwatch.GetElapsedTime(began).TotalSeconds > 5) throw new RadioException($"{Name} sends no samples. A firewall may keep them back.");
                continue;
            }
            uint header = BinaryPrimitives.ReadUInt32BigEndian(packet);
            int number = (int)(header >> 16) & 15;
            if (_last >= 0) LostPackets += (number - _last - 1) & 15;
            _last = number;

            int now = RateOf(packet);
            if (have > 0 && now != rate) { Emit(_iq.AsSpan(0, have), center, rate); have = 0; }
            _rate = rate = now;
            // A trailer of one word, if there is one, is no sample.
            int end = Math.Min(packet.Length, (int)(header & 0xFFFF) * 4) - ((header & 0x04000000) != 0 ? 4 : 0);
            int count = Math.Max(0, end - HeaderSize) / 8 * 2;
            if (_iq.Length < have + count) Array.Resize(ref _iq, have + count + 16384);
            // Unlike all else in the packet, the low byte comes first. Full scale is 32768.
            for (int i = 0; i < count; i++) _iq[have + i] = BinaryPrimitives.ReadSingleLittleEndian(packet.AsSpan(HeaderSize + 4 * i)) / 32768;
            have += count;
        }
        Emit(_iq.AsSpan(0, have), center, rate);
        return true;
    }

    private protected override void Close()
    {
        _keepAlive?.Dispose();
        if (_client is { Connected: true } && _lost is null)
        {
            if (_streamId != 0) Send($"stream remove 0x{_streamId:X}");
            // The last answer tells that all were taken.
            if (_panadapter != 0)
                try { Ask($"display panafall remove 0x{_panadapter:X}", "keeps its panadapter", CancellationToken.None); }
                catch (RadioException) { }
        }
        var (client, udp) = (_client, _udp);
        (_client, _udp, _keepAlive, _panadapter, _streamId) = (null, null, null, 0, 0);
        udp?.Dispose();
        client?.Dispose();
    }
}
