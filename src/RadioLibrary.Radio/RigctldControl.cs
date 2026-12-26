using System.Globalization;
using System.Net.Sockets;
using System.Text;
using RadioLibrary.Dsp;

namespace RadioLibrary.Radio;

/// <summary>Controls nearly any radio by <c>rigctld</c>, the server of Hamlib, on this or another computer.</summary>
public sealed class RigctldControl(string host = "127.0.0.1", int port = 4532) : RadioControl
{
    private const int Timeout = 5000;

    // The first is what the radio is told.
    private static readonly (DemodMode Mode, string[] Names)[] Modes =
    [
        (DemodMode.Usb, ["USB", "ECSSUSB"]), (DemodMode.Lsb, ["LSB", "ECSSLSB"]), (DemodMode.Cw, ["CW", "CWR", "CWN"]),
        (DemodMode.Nfm, ["FM", "FMN", "PKTFM", "PKTFMN"]), (DemodMode.Wfm, ["WFM"]), (DemodMode.Am, ["AM", "AMN", "PKTAM"]),
        (DemodMode.Sam, ["AMS", "SAM", "SAL", "SAH"]), (DemodMode.Dsb, ["DSB"]),
        (DemodMode.Digu, ["PKTUSB", "RTTYR"]), (DemodMode.Digl, ["PKTLSB", "RTTY"]),
    ];

    private TcpClient? _client;
    private StreamReader? _reader;
    private bool _needsVfo;

    public override string Name => $"rigctld at {host}:{port}";
    public override bool IsConnected => _client is not null;

    private protected override async Task Open(CancellationToken stop)
    {
        var client = new TcpClient { NoDelay = true };
        try { await client.ConnectAsync(host, port, stop).AsTask().WaitAsync(TimeSpan.FromMilliseconds(Timeout), stop).ConfigureAwait(false); }
        catch (Exception e) when (e is SocketException or TimeoutException)
        {
            client.Dispose();
            throw new RadioException($"rigctld does not answer at {host}:{port}.", e);
        }
        catch { client.Dispose(); throw; }
        (_client, _reader) = (client, new StreamReader(client.GetStream(), Encoding.ASCII));

        // Started with --vfo, it wants to be told the VFO every time.
        string answer = "";
        try { answer = await Ask("\\chk_vfo", stop).ConfigureAwait(false); }
        catch (RadioRefusedException) { }
        _needsVfo = answer.EndsWith('1');
    }

    private protected override Task Close()
    {
        _client?.Dispose();
        (_client, _reader) = (null, null);
        return Task.CompletedTask;
    }

    private string Command(string letter, string value = "") => (letter + (_needsVfo ? " currVFO" : "") + " " + value).TrimEnd();

    /// <returns>The first line of the answer.</returns>
    private async Task<string> Ask(string command, CancellationToken stop)
    {
        try
        {
            using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
            end.CancelAfter(Timeout);
            await _client!.GetStream().WriteAsync(Encoding.ASCII.GetBytes(command + "\n"), end.Token).ConfigureAwait(false);
            string line = await ReadLine(end.Token).ConfigureAwait(false);
            if (line.StartsWith("RPRT ", StringComparison.Ordinal) && int.TryParse(line.AsSpan(5), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int code) && code != 0)
                // -5: the radio is switched off, or its cable is out. -6 and -8 are troubles of the cable too.
                throw code is -5 or -6 or -8 ? new TimeoutException("The radio does not answer rigctld.") : new RadioRefusedException($"The radio refuses this (Hamlib error {-code}).");
            return line;
        }
        // An answer that comes later would be taken for the next one, so begin anew.
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            await Close().ConfigureAwait(false);
            throw new RadioException("rigctld does not answer any more.");
        }
        catch (OperationCanceledException) { await Close().ConfigureAwait(false); throw; }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            await Close().ConfigureAwait(false);
            throw new RadioException("The connection to rigctld is lost.", e);
        }
    }

    private async Task<string> ReadLine(CancellationToken stop) =>
        await _reader!.ReadLineAsync(stop).ConfigureAwait(false) ?? throw new IOException("closed");

    private protected override async Task<double> ReadFrequency(CancellationToken stop) => Number(await Ask(Command("f"), stop).ConfigureAwait(false));

    private static double Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        ? value : throw new TimeoutException("The answer of rigctld makes no sense: " + text);

    private protected override Task WriteFrequency(long frequency, CancellationToken stop) => Ask(Command("F", frequency.ToString(CultureInfo.InvariantCulture)), stop);

    private protected override async Task<DemodMode?> ReadMode(CancellationToken stop)
    {
        string name = await Ask(Command("m"), stop).ConfigureAwait(false);
        // The width comes in a line of its own.
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        end.CancelAfter(Timeout);
        try { await ReadLine(end.Token).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            await Close().ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            throw new RadioException("The connection to rigctld is lost.", e);
        }
        foreach (var (mode, names) in Modes) if (names.Contains(name)) return mode;
        return null;
    }

    private protected override Task WriteMode(DemodMode mode, CancellationToken stop)
    {
        string? name = Modes.FirstOrDefault(m => m.Mode == mode).Names?[0];
        // 0 is the usual width.
        return name is null ? throw new RadioRefusedException($"No radio has the mode {mode}.") : Ask(Command("M", name + " 0"), stop);
    }

    private protected override async Task<bool> ReadPtt(CancellationToken stop) => Number(await Ask(Command("t"), stop).ConfigureAwait(false)) != 0;

    private protected override Task WritePtt(bool transmit, CancellationToken stop) => Ask(Command("T", transmit ? "1" : "0"), stop);
}
