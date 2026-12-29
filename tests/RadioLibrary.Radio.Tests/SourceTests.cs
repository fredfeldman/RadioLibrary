using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RadioLibrary.Radio;

namespace RadioLibrary.Tests;

public class RtlTcpTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentQueue<(byte Command, uint Value)> _commands = new();
    private volatile TcpClient? _client;
    private byte[] _greeting = [.. "RTL0"u8, 0, 0, 0, 5, 0, 0, 0, 29];
    private volatile bool _sends = true;

    public RtlTcpTests()
    {
        _listener.Start();
        Background.Run(() => { try { while (true) Serve(_client = _listener.AcceptTcpClient()); } catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { } });
    }

    private void Serve(TcpClient client)
    {
        var stream = client.GetStream();
        stream.Write(_greeting);
        Background.Run(() =>
        {
            var command = new byte[5];
            try { while (true) { stream.ReadExactly(command); _commands.Enqueue((command[0], BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(1)))); } }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        });
        Background.Run(() =>
        {
            var block = Enumerable.Range(0, 1000).Select(i => (byte)(i % 2 == 0 ? 255 : 0)).ToArray();
            try { while (true) { if (_sends) stream.Write(block); Thread.Sleep(1); } }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        });
    }

    private RtlTcpSource Create() => new("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port) { SampleRate = 250_000, CenterFrequency = 98e6, Timeout = 60_000 };
    public void Dispose() { _listener.Stop(); _client?.Dispose(); }

    [Fact]
    public async Task Gives_samples_and_takes_settings()
    {
        using var source = Create();
        source.Gain = 20.7;
        var blocks = new ConcurrentQueue<(float I, float Q, double Center, int Rate)>();
        source.Samples += (iq, center, rate) => blocks.Enqueue((iq[0], iq[1], center, rate));
        source.Start();
        await Wait.For(() => !blocks.IsEmpty, "samples");
        Assert.True(blocks.TryPeek(out var first));
        Assert.Equal((127.5f / 128, -127.5f / 128, 98e6, 250_000), first);
        source.CenterFrequency = 101.5e6;
        source.Gain = null;
        await Wait.For(() => blocks.Any(b => b.Center == 101.5e6), "new frequency");
        await Wait.For(() => _commands.Count >= 7, "commands");
        Assert.Equal([(2, 250_000), (5, 0), (3, 1), (4, 207), (1, 98_000_000), (1, 101_500_000), (3, 0)], _commands.Select(c => ((int)c.Command, (int)c.Value)));
        source.Stop();
        Assert.False(source.IsRunning);
    }

    [Fact]
    public async Task Stop_does_not_wait_and_loss_is_told()
    {
        using var source = Create();
        Exception? error = null;
        source.Stopped += e => error = e;
        source.Start();
        _sends = false;
        await Task.Delay(100);
        var began = DateTime.UtcNow;
        source.Stop();
        // Far less than the time after which it gives up, however busy the computer is.
        Assert.InRange((DateTime.UtcNow - began).TotalSeconds, 0, 20);
        Assert.Null(error);

        source.Start();
        await Task.Delay(100);
        _client!.Dispose();
        await Wait.For(() => error is not null, "loss");
        Assert.IsType<RadioException>(error);
        Assert.False(source.IsRunning);
    }

    [Fact]
    public void Something_else_is_not_taken_for_it()
    {
        _greeting = Encoding.ASCII.GetBytes("HTTP/1.1 400");
        Assert.Contains("not rtl_tcp", Assert.Throws<RadioException>(() => Create().Start()).Message);
        _listener.Stop();
        Assert.Throws<RadioException>(() => Create().Start());
        Assert.Throws<ArgumentOutOfRangeException>(() => Create().SampleRate = 500_000);
    }
}

public class FlexTests
{
    /// <summary>Takes the commands of SmartSDR and sends IQ.</summary>
    private sealed class Fake : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private volatile TcpClient? _client;
        public readonly ConcurrentQueue<string> Commands = new();
        public string Refuses = "";
        public int Skip;
        public bool Only48;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Fake()
        {
            _listener.Start();
            Background.Run(() => { try { while (true) Serve(_client = _listener.AcceptTcpClient()); } catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException or IOException) { } });
        }

        private void Serve(TcpClient client)
        {
            using var udp = new UdpClient();
            using var sending = new CancellationTokenSource();
            int port = 0, rate = 48000;
            var stream = client.GetStream();
            stream.Write("V1.4.0.0\nH1A2B3C4D\nS0|radio slices=2\n"u8);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                var parts = line[1..].Split('|');
                string command = parts[1];
                if (command != "ping") Commands.Enqueue(command);
                string answer = "0|";
                if (Refuses != "" && command.StartsWith(Refuses)) answer = "50000003|Unable to do that";
                else if (command.StartsWith("client udpport")) port = int.Parse(command.Split(' ')[2]);
                else if (command.StartsWith("display panafall create")) answer = "0|0x40000001,0x42000001";
                else if (command.StartsWith("stream create"))
                {
                    answer = "0|20000001";
                    _ = Task.Run(async () =>
                    {
                        for (int n = 0; !sending.IsCancellationRequested; n++)
                        {
                            if (n == 5) n += Skip;
                            udp.Send(Packet(n, Volatile.Read(ref rate)), new IPEndPoint(IPAddress.Loopback, port));
                            await Task.Delay(2);
                        }
                    });
                }
                else if (command.Contains("daxiq_rate=") && !Only48) Volatile.Write(ref rate, int.Parse(command.Split('=')[1]));
                stream.Write(Encoding.ASCII.GetBytes($"R{parts[0]}|{answer}\n"));
            }
            sending.Cancel();
        }

        private static byte[] Packet(int number, int rate)
        {
            var packet = new byte[28 + 512 * 8];
            BinaryPrimitives.WriteUInt32BigEndian(packet, 0x18D00000u | (uint)(number & 15) << 16 | (uint)(packet.Length / 4));
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), 0x20000001);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), 0x1C2D);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), rate switch { 24000 => 0x534C02E3, 48000 => 0x534C02E4, 96000 => 0x534C02E5, _ => 0x534C02E6 });
            for (int i = 0; i < 1024; i++) BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(28 + 4 * i), i % 2 == 0 ? 16384 : -8192);
            return packet;
        }

        public void Dispose() { _listener.Stop(); _client?.Dispose(); }
    }

    [Fact]
    public async Task Gives_samples_and_cleans_up()
    {
        using var fake = new Fake { Skip = 3 };
        using var source = new FlexSource("127.0.0.1", fake.Port, 2) { SampleRate = 96000, CenterFrequency = 7.1e6 };
        var blocks = new ConcurrentQueue<(float I, float Q, double Center, int Rate)>();
        source.Samples += (iq, center, rate) => blocks.Enqueue((iq[0], iq[1], center, rate));
        source.Start();
        await Wait.For(() => blocks.Any(b => b.Rate == 96000), "samples");
        Assert.Contains((0.5f, -0.25f, 7.1e6, 96000), blocks);
        Assert.Equal(3, source.LostPackets);
        source.CenterFrequency = 14.0745e6;
        await Wait.For(() => fake.Commands.Contains("display pan set 0x40000001 center=14.074500"), "tuning");
        source.Stop();
        Assert.Contains("display pan set 0x40000001 daxiq_channel=2", fake.Commands);
        Assert.Contains("stream remove 0x20000001", fake.Commands);
        Assert.Equal("display panafall remove 0x40000001", fake.Commands.Last());
        Assert.DoesNotContain(fake.Commands, c => c.Contains("xmit") || c.Contains("transmit"));
    }

    [Fact]
    public async Task Tells_the_rate_that_really_comes()
    {
        using var fake = new Fake { Only48 = true };
        using var source = new FlexSource("127.0.0.1", fake.Port) { SampleRate = 192000 };
        int seen = 0;
        source.Samples += (_, _, rate) => seen = rate;
        source.Start();
        await Wait.For(() => seen != 0, "samples");
        Assert.Equal((48000, 48000), (seen, source.SampleRate));
    }

    [Fact]
    public async Task A_refusal_and_a_loss_are_told()
    {
        using var fake = new Fake { Refuses = "display panafall create" };
        using var source = new FlexSource("127.0.0.1", fake.Port);
        Assert.Contains("no free panadapter", Assert.Throws<RadioException>(source.Start).Message);
        fake.Refuses = "";
        Exception? error = null;
        source.Stopped += e => error = e;
        source.Start();
        fake.Dispose();
        await Wait.For(() => error is not null, "loss");
        Assert.IsType<RadioException>(error);
    }

    [Fact]
    public void The_announcement_is_understood()
    {
        var packet = new byte[28].Concat(Encoding.ASCII.GetBytes("model=FLEX-8400 serial=1234 version=4.3.19 nickname=My_Radio ip=10.0.0.5 port=4992 status=Available\0\0")).ToArray();
        Assert.Null(FlexSource.ParseDiscovery(packet, IPAddress.Loopback));
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), 0x534CFFFF);
        var radio = FlexSource.ParseDiscovery(packet, IPAddress.Loopback)!;
        Assert.Equal(("FLEX-8400 My Radio", "Available", "10.0.0.5", 4992), (radio.ToString(), radio.Status, radio.Address.ToString(), radio.Port));
    }
}
