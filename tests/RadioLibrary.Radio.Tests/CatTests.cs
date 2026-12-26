using System.Net;
using System.Net.Sockets;
using System.Text;
using RadioLibrary.Dsp;
using RadioLibrary.Radio;

namespace RadioLibrary.Tests;

/// <summary>Both ends of a connection that behaves as a cable.</summary>
internal static class Cable
{
    public static (NetworkStream App, NetworkStream Radio) Create()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var app = new TcpClient();
        app.Connect((IPEndPoint)listener.LocalEndpoint);
        var radio = listener.AcceptTcpClient();
        listener.Stop();
        app.NoDelay = radio.NoDelay = true;
        return (app.GetStream(), radio.GetStream());
    }
}

public class RigctldTests
{
    /// <summary>Answers as rigctld does.</summary>
    private sealed class Fake : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private volatile TcpClient? _client;
        public double Frequency = 145e6;
        public string Mode = "FM", Error = "";
        public bool Ptt, NeedsVfo;
        public volatile bool Silent;
        public int Connections;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Fake()
        {
            _listener.Start();
            Background.Run(() =>
            {
                try { while (true) Serve(_client = _listener.AcceptTcpClient()); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
            });
        }

        private void Serve(TcpClient client)
        {
            Connections++;
            try
            {
                using var reader = new StreamReader(client.GetStream());
                while (reader.ReadLine() is { } line)
                    if (!Silent) client.GetStream().Write(Encoding.ASCII.GetBytes(Answer(line)));
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }

        private string Answer(string line)
        {
            if (line == "\\chk_vfo") return NeedsVfo ? "1\n" : "0\n";
            var words = line.Split(' ').ToList();
            if (NeedsVfo)
            {
                if (words.Count < 2 || words[1] != "currVFO") return "RPRT -1\n";
                words.RemoveAt(1);
            }
            if (Error != "") return Error;
            switch (words[0])
            {
                case "f": return $"{Frequency:0}\n";
                case "F": Frequency = double.Parse(words[1]); return "RPRT 0\n";
                case "m": return $"{Mode}\n15000\n";
                case "M" when words[1] == "DSB" || words[2] != "0": return "RPRT -9\n";
                case "M": Mode = words[1]; return "RPRT 0\n";
                case "t": return Ptt ? "1\n" : "0\n";
                case "T": Ptt = words[1] == "1"; return "RPRT 0\n";
                default: return "RPRT -4\n";
            }
        }

        public void Drop() => _client?.Dispose();
        public void Dispose() { _listener.Stop(); Drop(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sets_and_reads(bool vfo)
    {
        using var fake = new Fake { NeedsVfo = vfo };
        await using var radio = new RigctldControl("127.0.0.1", fake.Port);
        await radio.ConnectAsync();
        Assert.Equal(145e6, await radio.GetFrequencyAsync());
        Assert.Equal(DemodMode.Nfm, await radio.GetModeAsync());
        await radio.SetFrequencyAsync(14_074_000);
        await radio.SetModeAsync(DemodMode.Digu);
        Assert.Equal((14_074_000, "PKTUSB"), (fake.Frequency, fake.Mode));
        Assert.Equal(DemodMode.Digu, await radio.GetModeAsync());
        fake.Mode = "D-STAR";
        Assert.Null(await radio.GetModeAsync());

        await radio.SetPttAsync(true);
        Assert.True(await radio.GetPttAsync());
        await radio.DisconnectAsync();
        // The answer has come before the connection was closed.
        Assert.False(fake.Ptt);
        Assert.False(radio.IsConnected);
    }

    [Fact]
    public async Task Refusals_and_silence_of_the_radio_keep_the_connection()
    {
        using var fake = new Fake();
        await using var radio = new RigctldControl("127.0.0.1", fake.Port);
        await radio.ConnectAsync();
        await Assert.ThrowsAsync<RadioRefusedException>(() => radio.SetModeAsync(DemodMode.Dsb));
        await Assert.ThrowsAsync<RadioRefusedException>(() => radio.SetModeAsync(DemodMode.Raw));
        fake.Error = "RPRT -5\n";
        await Assert.ThrowsAsync<TimeoutException>(() => radio.GetFrequencyAsync());
        fake.Error = "";
        Assert.Equal(145e6, await radio.GetFrequencyAsync());
        Assert.Equal(1, fake.Connections);
    }

    [Fact]
    public async Task A_late_answer_is_not_taken_for_another()
    {
        using var fake = new Fake();
        await using var radio = new RigctldControl("127.0.0.1", fake.Port);
        await radio.ConnectAsync();
        fake.Silent = true;
        using (var stop = new CancellationTokenSource(100))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => radio.GetFrequencyAsync(stop.Token));
        Assert.False(radio.IsConnected);
        fake.Silent = false;
        await radio.ConnectAsync();
        Assert.Equal(DemodMode.Nfm, await radio.GetModeAsync());
    }

    [Fact]
    public async Task Loss_is_noticed_and_a_transmitter_is_stopped_later()
    {
        using var fake = new Fake();
        await using var radio = new RigctldControl("127.0.0.1", fake.Port);
        await radio.ConnectAsync();
        await radio.SetPttAsync(true);
        fake.Drop();
        await Assert.ThrowsAsync<RadioException>(() => radio.GetFrequencyAsync());
        Assert.False(radio.IsConnected);
        Assert.True(fake.Ptt);
        await radio.ConnectAsync();
        Assert.False(fake.Ptt);
    }

    [Fact]
    public async Task Nothing_there_is_told()
    {
        var fake = new Fake();
        int port = fake.Port;
        fake.Dispose();
        Assert.Contains("rigctld", (await Assert.ThrowsAsync<RadioException>(() => new RigctldControl("127.0.0.1", port).ConnectAsync())).Message);
    }
}

public class IcomSerialTests : IDisposable
{
    private readonly NetworkStream _app, _radio;
    private readonly List<string> _commands = [];
    private byte _address = 0x94;
    private bool _hasData = true, _ptt;
    private byte[] _frequency = CivFrame.ToBcd(7_100_000, 5);
    private byte _mode = 1, _data;

    public IcomSerialTests()
    {
        (_app, _radio) = Cable.Create();
        new Thread(Serve) { IsBackground = true }.Start();
    }

    private IcomSerial Create(byte? address = null) => new("COM99", address, () => (_app, _app));

    private void Serve()
    {
        var buffer = new List<byte>();
        try
        {
            while (_radio.ReadByte() is >= 0 and var b)
            {
                // The cable brings back what was sent.
                _radio.WriteByte((byte)b);
                buffer.Add((byte)b);
                while (CivFrame.Extract(buffer) is { } frame)
                {
                    var data = CivFrame.GetData(frame);
                    if (frame[2] != _address && !(frame[2] == 0 && frame[4] == 0x19)) continue;
                    lock (_commands) _commands.Add(Convert.ToHexString(frame[4..^1]));
                    byte[] ok = [0xFB], no = [0xFA];
                    byte[] reply = frame[4] switch
                    {
                        0x19 => [0x19, 0x00, 0x94],
                        0x03 => [0x03, .. _frequency],
                        0x05 => Do(() => _frequency = data),
                        0x04 => [0x04, _mode, 1],
                        0x06 => Do(() => _mode = data[0]),
                        0x1A when !_hasData => no,
                        0x1A when data.Length == 1 => [0x1A, 0x06, _data, 1],
                        0x1A => Do(() => _data = data[1]),
                        0x1C when data.Length == 1 => [0x1C, 0x00, (byte)(_ptt ? 1 : 0)],
                        0x1C => Do(() => _ptt = data[1] == 1),
                        _ => no,
                    };
                    _radio.Write(CivFrame.BuildFor(0xE0, _address, reply));
                    byte[] Do(Action action) { action(); return ok; }
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public void Dispose() { _app.Dispose(); _radio.Dispose(); }

    [Fact]
    public async Task Finds_the_radio_and_controls_it()
    {
        await using var radio = Create();
        await radio.ConnectAsync();
        Assert.Equal(0x94, radio.Address);
        await radio.SetFrequencyAsync(14_074_000);
        await radio.SetModeAsync(DemodMode.Digu);
        Assert.Equal(14_074_000, await radio.GetFrequencyAsync());
        Assert.Equal(DemodMode.Digu, await radio.GetModeAsync());
        Assert.Equal((1, 1), (_mode, _data));
        await radio.SetPttAsync(true);
        Assert.True(await radio.GetPttAsync());
        await radio.DisposeAsync();
        Assert.False(_ptt);
    }

    [Fact]
    public async Task An_old_radio_without_data_modes_works()
    {
        (_hasData, _address, _frequency) = (false, 0x1A, CivFrame.ToBcd(7_100_000, 4));
        await using var radio = Create(0x1A);
        await radio.ConnectAsync();
        Assert.Equal(7_100_000, await radio.GetFrequencyAsync());
        Assert.Equal(DemodMode.Usb, await radio.GetModeAsync());
        await radio.SetModeAsync(DemodMode.Lsb);
        Assert.Equal(0, _mode);
        await Assert.ThrowsAsync<RadioRefusedException>(() => radio.SetModeAsync(DemodMode.Digu));
        Assert.DoesNotContain(_commands, c => c.StartsWith("19"));
    }

    [Fact]
    public async Task A_pulled_cable_is_noticed()
    {
        await using var radio = Create();
        await radio.ConnectAsync();
        _radio.Dispose();
        await Wait.For(() => !radio.IsConnected, "loss");
        Assert.Contains("COM99", (await Assert.ThrowsAsync<RadioException>(() => radio.GetFrequencyAsync())).Message);
    }

    [Fact]
    public async Task Tells_that_nobody_answers()
    {
        _address = 0x55;
        await using var radio = Create(0x94);
        Assert.Contains("No Icom radio answers", (await Assert.ThrowsAsync<RadioException>(() => radio.ConnectAsync())).Message);
        await Assert.ThrowsAsync<RadioException>(() => new IcomSerial("COM_NOT_THERE").ConnectAsync());
    }
}
