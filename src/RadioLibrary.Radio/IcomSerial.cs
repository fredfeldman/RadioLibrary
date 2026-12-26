using System.Diagnostics.CodeAnalysis;
using System.IO.Ports;

namespace RadioLibrary.Radio;

/// <summary>Controls an Icom radio by USB or a CI-V cable.</summary>
public sealed class IcomSerial : IcomControl
{
    private readonly string _port;
    private readonly byte? _address;
    private readonly Func<(Stream Stream, IDisposable Owner)> _open;
    private IDisposable? _owner;
    private volatile CivExchange? _civ, _listening;
    private volatile Exception? _lost;
    private byte _found;

    /// <param name="port">Such as COM3. See <see cref="Ports"/>.</param>
    /// <param name="baudRate">As set in the radio. With "Auto" there, any will do.</param>
    /// <param name="address">The CI-V address, as set in the radio, such as 0x94 for the IC-7300. Null finds it, except with old radios.</param>
    public IcomSerial(string port, int baudRate = 19200, byte? address = null) : this(port, address, () =>
    {
        // RTS and DTR stay off: many radios can be set to transmit by them.
        var serial = new SerialPort(port, baudRate, Parity.None, 8, StopBits.One) { ReadTimeout = 500, WriteTimeout = 1000, DtrEnable = false, RtsEnable = false, Handshake = Handshake.None };
        try { serial.Open(); }
        catch { serial.Dispose(); throw; }
        return (serial.BaseStream, serial);
    }) { }

    internal IcomSerial(string port, byte? address, Func<(Stream, IDisposable)> open)
    {
        if (address is 0 or >= 0xE0) throw new ArgumentOutOfRangeException(nameof(address));
        (_port, _address, _open) = (port, address, open);
    }

    /// <summary>The serial ports of this computer.</summary>
    public static IReadOnlyList<string> Ports() => [.. SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal)];

    public override string Name => $"Icom at {_port}";
    public override byte Address => _found;
    public override bool IsConnected => _civ is not null && _lost is null;

    private protected override async Task Open(CancellationToken stop)
    {
        _lost = null;
        Stream stream;
        try { (stream, _owner) = _open(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            throw new RadioException(e is UnauthorizedAccessException ? $"{_port} is in use by another program." : $"{_port} cannot be opened: {e.Message}", e);
        }

        var civ = new CivExchange(bytes => stream.Write(bytes), new IcomLog(Log));
        if (_address is { } address) civ.RadioAddress = address;
        _listening = civ;
        new Thread(() => Listen(stream, civ)) { IsBackground = true, Name = "CI-V" }.Start();
        try
        {
            // The answer to a frequency tells as well that it is there, and all radios know it.
            if (_address is not null) await civ.ExchangeAsync(CivFrame.Build(0x03), ReplyTimeout, stop).ConfigureAwait(false);
            else if (await civ.FindRadioAsync(4, stop).ConfigureAwait(false) is null) throw new TimeoutException();
        }
        catch (Exception e) when (e is TimeoutException or IOException or InvalidOperationException)
        {
            throw new RadioException($"No Icom radio answers at {_port}. Check that it is on, and its baud rate and CI-V address.", e);
        }
        _found = civ.RadioAddress;
        _civ = civ;
    }

    private void Listen(Stream stream, CivExchange civ)
    {
        var bytes = new byte[256];
        while (true)
            try
            {
                int count = stream.Read(bytes);
                if (count == 0) throw new IOException("The port was closed.");
                civ.Receive(bytes.AsSpan(0, count));
            }
            catch (TimeoutException) { }
            // The cable was pulled out, or this one has closed it.
            catch (Exception e)
            {
                if (_listening == civ) _lost = e;
                return;
            }
    }

    [DoesNotReturn]
    private protected override void ThrowLost()
    {
        if (_lost is { } lost) throw new RadioException($"The connection at {_port} is lost.", lost);
        base.ThrowLost();
    }

    private protected override async Task<byte[]> Exchange(byte[] frame, CancellationToken stop)
    {
        if (!IsConnected) ThrowLost();
        try { return await _civ!.ExchangeAsync(frame, ReplyTimeout, stop).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            _lost = e;
            throw new RadioException($"The connection at {_port} is lost.", e);
        }
    }

    private protected override Task Close()
    {
        (_civ, _listening) = (null, null);
        var owner = _owner;
        _owner = null;
        try { owner?.Dispose(); }
        // One that was pulled out complains.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return Task.CompletedTask;
    }
}
