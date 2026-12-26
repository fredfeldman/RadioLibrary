using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace RadioLibrary.Radio;

/// <summary>Turns nearly any rotator by <c>rotctld</c>, the server of Hamlib, on this or another computer.</summary>
/// <remarks>Calls wait for each other, so they may come from any thread. A rotator moves an antenna: know that it is free to turn.</remarks>
public sealed class RotctldControl(string host = "127.0.0.1", int port = 4533) : IDisposable
{
    private const int Timeout = 5000;

    private readonly SemaphoreSlim _one = new(1, 1);
    private TcpClient? _client;
    private StreamReader? _reader;

    public bool IsConnected => _client is not null;

    /// <exception cref="RadioException">rotctld does not answer.</exception>
    public async Task ConnectAsync(CancellationToken cancellation = default)
    {
        await _one.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_client is not null) return;
            var client = new TcpClient { NoDelay = true };
            try { await client.ConnectAsync(host, port, cancellation).AsTask().WaitAsync(TimeSpan.FromMilliseconds(Timeout), cancellation).ConfigureAwait(false); }
            catch (Exception e) when (e is SocketException or TimeoutException)
            {
                client.Dispose();
                throw new RadioException($"rotctld does not answer at {host}:{port}.", e);
            }
            catch { client.Dispose(); throw; }
            (_client, _reader) = (client, new StreamReader(client.GetStream(), Encoding.ASCII));
        }
        finally { _one.Release(); }
    }

    /// <summary>In degrees. The azimuth may be below 0 or above 360 with rotators that can turn further.</summary>
    public async Task<(double Azimuth, double Elevation)> GetPositionAsync(CancellationToken cancellation = default)
    {
        var lines = await Ask("p", 2, cancellation).ConfigureAwait(false);
        return (Number(lines[0]), Number(lines[1]));

        static double Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value : throw new RadioException("The answer of rotctld makes no sense: " + text);
    }

    /// <summary>Begins to turn there, and does not wait until it has arrived.</summary>
    /// <param name="azimuth">In degrees from north.</param>
    /// <param name="elevation">In degrees from the horizon. Up to 180 for those that can go over the top.</param>
    public Task SetPositionAsync(double azimuth, double elevation, CancellationToken cancellation = default)
    {
        if (!(azimuth is >= -360 and <= 720)) throw new ArgumentOutOfRangeException(nameof(azimuth));
        if (!(elevation is >= -90 and <= 180)) throw new ArgumentOutOfRangeException(nameof(elevation));
        return Ask(FormattableString.Invariant($"P {azimuth:0.0#} {elevation:0.0#}"), 1, cancellation);
    }

    /// <summary>Stops turning at once.</summary>
    public Task StopAsync(CancellationToken cancellation = default) => Ask("S", 1, cancellation);

    /// <summary>Turns to where it is safe in a storm.</summary>
    public Task ParkAsync(CancellationToken cancellation = default) => Ask("K", 1, cancellation);

    private async Task<string[]> Ask(string command, int lines, CancellationToken cancellation)
    {
        await _one.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_client is not { } client || _reader is not { } reader) throw new RadioException("There is no connection to rotctld.");
            using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            end.CancelAfter(Timeout);
            try
            {
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(command + "\n"), end.Token).ConfigureAwait(false);
                var answer = new string[lines];
                for (int n = 0; n < lines; n++)
                {
                    answer[n] = await reader.ReadLineAsync(end.Token).ConfigureAwait(false) ?? throw new IOException("closed");
                    if (answer[n].StartsWith("RPRT ", StringComparison.Ordinal) && answer[n] != "RPRT 0")
                        throw new RadioRefusedException($"The rotator refuses this (Hamlib error {answer[n][5..].TrimStart('-')}).");
                }
                return answer;
            }
            // An answer that comes later would be taken for the next one, so begin anew.
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                Close();
                throw new RadioException("rotctld does not answer any more.");
            }
            catch (OperationCanceledException) { Close(); throw; }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                Close();
                throw new RadioException("The connection to rotctld is lost.", e);
            }
        }
        finally { _one.Release(); }
    }

    private void Close()
    {
        _client?.Dispose();
        (_client, _reader) = (null, null);
    }

    /// <summary>Ends the connection. A rotator that turns goes on to where it was sent.</summary>
    public void Dispose() => Close();
}
