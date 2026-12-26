using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RadioLibrary.Tests;

namespace RadioLibrary.Radio.Tests;

public class RotatorTests
{
    /// <summary>Answers as rotctld does.</summary>
    private sealed class Fake : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private volatile TcpClient? _client;
        public readonly ConcurrentQueue<string> Commands = new();
        public volatile bool Silent;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Fake()
        {
            _listener.Start();
            Background.Run(() =>
            {
                try
                {
                    while (true)
                    {
                        _client = _listener.AcceptTcpClient();
                        try
                        {
                            using var reader = new StreamReader(_client.GetStream());
                            string position = "0.000000\n0.000000\n";
                            while (reader.ReadLine() is { } line)
                            {
                                Commands.Enqueue(line);
                                if (Silent) continue;
                                var words = line.Split(' ');
                                bool beyond = words[0] == "P" && double.Parse(words[2], System.Globalization.CultureInfo.InvariantCulture) > 90;
                                if (words[0] == "P" && !beyond) position = $"{words[1]}\n{words[2]}\n";
                                _client.GetStream().Write(Encoding.ASCII.GetBytes(words[0] == "p" ? position : beyond ? "RPRT -1\n" : "RPRT 0\n"));
                            }
                        }
                        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
                    }
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
            });
        }

        public void Dispose() { _listener.Stop(); _client?.Dispose(); }
    }

    [Fact]
    public async Task Turns_and_tells_where_it_is()
    {
        using var fake = new Fake();
        using var rotator = new RotctldControl("127.0.0.1", fake.Port);
        await Assert.ThrowsAsync<RadioException>(() => rotator.GetPositionAsync());
        await rotator.ConnectAsync();
        await rotator.SetPositionAsync(123.456, 7);
        Assert.Equal((123.46, 7), await rotator.GetPositionAsync());
        await Assert.ThrowsAsync<RadioRefusedException>(() => rotator.SetPositionAsync(10, 120));
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = rotator.SetPositionAsync(double.NaN, 0); });
        await rotator.StopAsync();
        await rotator.ParkAsync();
        Assert.Equal(["P 123.46 7.0", "p", "P 10.0 120.0", "S", "K"], fake.Commands);
        Assert.True(rotator.IsConnected);
    }

    [Fact]
    public async Task Begins_anew_after_an_answer_that_never_came()
    {
        using var fake = new Fake { Silent = true };
        using var rotator = new RotctldControl("127.0.0.1", fake.Port);
        await rotator.ConnectAsync();
        using (var stop = new CancellationTokenSource(100)) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rotator.GetPositionAsync(stop.Token));
        Assert.False(rotator.IsConnected);
        fake.Silent = false;
        await rotator.ConnectAsync();
        Assert.Equal((0, 0), await rotator.GetPositionAsync());
        fake.Dispose();
        await Assert.ThrowsAsync<RadioException>(() => rotator.GetPositionAsync());
        await Assert.ThrowsAsync<RadioException>(() => rotator.ConnectAsync());
    }
}
