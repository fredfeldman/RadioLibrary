using System.Net;
using System.Net.Sockets;
using System.Diagnostics.CodeAnalysis;
using RadioLibrary.Dsp;

namespace RadioLibrary.Radio;

/// <summary>How the two bands of the IC-9700 work together.</summary>
public enum Ic9700Operation
{
    /// <summary>Receives and transmits on one frequency.</summary>
    Simplex,
    /// <summary>Two frequencies in one band, in turn.</summary>
    Split,
    /// <summary>Two bands at the same time: receives on the main one, transmits on the sub one.</summary>
    Satellite,
}

/// <summary>Where the radio is. The ports are those of its menu, under SET, Network.</summary>
public sealed record Ic9700Address(string Host, string UserName, string Password)
{
    public int ControlPort { get; init; } = 50001;
    /// <summary>The one called Serial Port in the menu. If it is not changed here, the radio tells it.</summary>
    public int CivPort { get; init; } = 50002;
    /// <summary>If it is not changed here, the radio tells it.</summary>
    public int AudioPort { get; init; } = 50003;

    /// <summary>Without the password.</summary>
    public override string ToString() => $"{Host}:{ControlPort}";
}

/// <summary>
/// The Icom IC-9700 over the network, without RS-BA1 and without a program beside it: control, and the sound it receives.
/// </summary>
/// <remarks>
/// In the radio, Network Control must be on, and a user with a password be set up. It takes one program at a time. The
/// sound of the microphone is not sent.
/// </remarks>
/// <param name="withSound">Whether <see cref="Sound"/> is wanted. It takes about 800 kbit/s.</param>
// Ported from NineTether, https://github.com/fredfeldman/My9700, by way of SkyRoof. The order of the commands for split and
// satellite is that of the IC-9700.json of SkyCAT (MIT license), https://github.com/VE3NEA/SkyCAT
public sealed class Ic9700(Ic9700Address address, bool withSound = true) : IcomControl
{
    /// <summary>The samples a second of <see cref="Sound"/>.</summary>
    public const int SoundRate = IcomPacket.AudioSamplingRate;

    /// <summary>In ms, how long to wait for whether the radio takes us. The tests have a longer one.</summary>
    internal int StatusTimeout { get; init; } = 2000;

    private readonly object _lock = new();
    private IcomControlStream? _control;
    private IcomCivStream? _civ;
    private IcomAudioStream? _audio;
    private CancellationTokenSource? _connection;
    private volatile RadioException? _lost;
    private volatile bool _connected;
    private bool _soundRefused;
    private byte _address = CivFrame.Radio;

    /// <summary>What it receives: one channel, -1 to 1. Comes on a thread of its own; do not wait there.</summary>
    public event Action<float[]>? Sound;

    public override string Name => $"IC-9700 at {address.Host}";
    public override byte Address => _address;
    public override bool IsConnected => _connected && _lost is null;

    /// <summary>False if the radio has refused the sound, which it does if another setting there does not allow it.</summary>
    public bool HasSound => withSound && !_soundRefused;

    // ── Connection ──

    [DoesNotReturn]
    private protected override void ThrowLost()
    {
        if (_lost is { } lost) throw new RadioException(lost.Message, lost) { CanRetry = lost.CanRetry };
        base.ThrowLost();
    }

    private protected override async Task Open(CancellationToken stop)
    {
        if (string.IsNullOrWhiteSpace(address.Host)) throw new RadioException("The address of the radio is missing.") { CanRetry = false };
        if (string.IsNullOrWhiteSpace(address.UserName) || address.Password == "") throw new RadioException("The user name or password is missing.") { CanRetry = false };

        var ip = await FindAddress(address.Host.Trim(), stop).ConfigureAwait(false);
        Log?.Invoke($"Connecting to {ip}:{address.ControlPort}");
        await Connect(ip, HasSound, stop).ConfigureAwait(false);
        Operation = Ic9700Operation.Simplex;
        _connected = true;
        Log?.Invoke("Connected");
    }

    private static async Task<IPAddress> FindAddress(string host, CancellationToken stop)
    {
        try
        {
            if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork) return ip;
            return (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, stop).ConfigureAwait(false)).First();
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException or ArgumentException)
        {
            throw new RadioException($"The address of the radio is not found: {host}", e);
        }
    }

    private async Task Connect(IPAddress ip, bool sound, CancellationToken stop)
    {
        // Canceled when the radio closes the connection. It stays in use after connecting, so it does not depend on stop.
        var connection = new CancellationTokenSource();
        lock (_lock) (_lost, _connection) = (null, connection);
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(connection.Token, stop);
        var log = new IcomLog(Log);

        void OnLost(RadioException reason)
        {
            lock (_lock)
            {
                if (_connection != connection || _lost is not null) return;
                _lost = reason;
            }
            log.Info(reason.Message);
            try { connection.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        uint id = (uint)Random.Shared.Next(1, int.MaxValue);
        var control = _control = new(new(ip, address.ControlPort), id, log) { StatusTimeout = StatusTimeout };
        control.Lost += OnLost;
        var civ = _civ = new(new(ip, address.CivPort), id, log);
        civ.Lost += OnLost;
        IcomAudioStream? audio = null;
        if (sound)
        {
            // Control is more important, and works without the sound.
            audio = _audio = new(new(ip, address.AudioPort), id, log);
            audio.Lost += reason => log.Info($"No sound: {reason.Message}");
            audio.AudioReceived += samples => Sound?.Invoke(samples);
        }

        try
        {
            // The radio needs to know our ports before it opens the streams.
            var status = await control.LoginAsync(address.UserName.Trim(), address.Password, civ.LocalPort, audio?.LocalPort ?? 0, connecting.Token).ConfigureAwait(false);
            if (status?.Error == IcomPacket.AudioRefusedError && sound)
            {
                log.Info("The radio has refused the sound, connecting without it");
                _soundRefused = true;
                await Close().ConfigureAwait(false);
                await Connect(ip, false, stop).ConfigureAwait(false);
                return;
            }
            if (status is not null && status.Error != 0) throw new RadioException($"The radio has refused the connection, error 0x{status.Error:X8}");
            // With port forwarding, those that the radio knows would be wrong.
            if (status is not null && status.CivPort != 0 && address.CivPort == 50002) civ.RemoteEndPoint.Port = status.CivPort;
            if (status is not null && status.AudioPort != 0 && address.AudioPort == 50003 && audio is not null) audio.RemoteEndPoint.Port = status.AudioPort;

            try { await civ.OpenAsync(connecting.Token).ConfigureAwait(false); }
            catch (TimeoutException) { throw control.IsUsedByOther ? control.GetBusyError() : new RadioException("The radio does not open the CI-V connection"); }

            byte? model = await civ.Civ.FindRadioAsync(6, connecting.Token).ConfigureAwait(false);
            if (model is null) throw new RadioException("The radio does not reply to the CI-V commands. Check that it is turned on");
            if (model != CivFrame.Radio) throw new RadioException($"The radio is not an IC-9700, its model code is {model:X2}h") { CanRetry = false };
            _address = civ.Civ.RadioAddress;

            if (audio is not null)
                try { await audio.OpenAsync(connecting.Token).ConfigureAwait(false); }
                catch (TimeoutException) { log.Info("The radio does not open the audio connection"); }
        }
        catch (OperationCanceledException) when (_lost is not null && !stop.IsCancellationRequested) { ThrowLost(); }
    }

    private protected override async Task Close()
    {
        _connected = false;
        IcomStream?[] streams = [_audio, _civ, _control];
        (_audio, _civ, _control) = (null, null, null);
        CancellationTokenSource? connection;
        lock (_lock) (connection, _connection) = (_connection, null);
        foreach (var stream in streams)
            if (stream is not null) await stream.DisposeAsync().ConfigureAwait(false);
        connection?.Dispose();
    }

    private protected override async Task<byte[]> Exchange(byte[] frame, CancellationToken stop)
    {
        var (civ, connection) = (_civ, _connection);
        if (civ is null || connection is null || _lost is not null) ThrowLost();
        using var either = CancellationTokenSource.CreateLinkedTokenSource(connection.Token, stop);
        try { return await civ.Civ.ExchangeAsync(frame, ReplyTimeout, either.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { ThrowLost(); throw; }
    }

    // ── Two frequencies ──

    /// <summary>As set by <see cref="SetOperationAsync"/>. After connecting, the radio is left as it is, and this is Simplex.</summary>
    public Ic9700Operation Operation { get; private set; }

    /// <summary>
    /// Sets how the bands work together. Except in Simplex, set both frequencies after it: frequency and mode are then those
    /// of the receiver, and the transmitter has its own.
    /// </summary>
    public Task SetOperationAsync(Ic9700Operation operation, CancellationToken cancellation = default) => One(async stop =>
    {
        bool satellite = operation == Ic9700Operation.Satellite;
        const string no = "The radio refuses to change that.";
        if (!satellite) Must(await Write(stop, 0x16, 0x5A, 0).ConfigureAwait(false), no);
        // Dual watch off. It may be refused.
        await Write(stop, 0x16, 0x59, 0).ConfigureAwait(false);
        // Automatic repeater offset off, which would change the tone. Only the versions of some regions have it.
        await Write(stop, 0x1A, 0x05, 0x00, 0x47, 0).ConfigureAwait(false);
        Must(await Write(stop, 0x0F, (byte)(operation == Ic9700Operation.Split ? 1 : 0)).ConfigureAwait(false), no);
        if (satellite) Must(await Write(stop, 0x16, 0x5A, 1).ConfigureAwait(false), no);
        Operation = operation;
        return true;
    }, cancellation);

    /// <summary>In Hz, where it transmits.</summary>
    public Task<double> GetTransmitFrequencyAsync(CancellationToken cancellation = default) => One(stop => ReadFrequency(true, stop), cancellation);

    /// <param name="frequency">In Hz.</param>
    public Task SetTransmitFrequencyAsync(double frequency, CancellationToken cancellation = default)
    {
        if (!(frequency is > 0 and < 1e12)) throw new ArgumentOutOfRangeException(nameof(frequency));
        return One(async stop => { await WriteFrequency((long)Math.Round(frequency), true, stop).ConfigureAwait(false); return true; }, cancellation);
    }

    public Task SetTransmitModeAsync(DemodMode mode, CancellationToken cancellation = default) =>
        One(async stop => { await WriteMode(mode, true, stop).ConfigureAwait(false); return true; }, cancellation);

    /// <summary>The tone that opens a repeater or satellite (CTCSS).</summary>
    /// <param name="hz">Such as 67. Null switches it off.</param>
    public Task SetToneAsync(double? hz, CancellationToken cancellation = default)
    {
        if (hz is < 60 or > 260 || hz is double.NaN) throw new ArgumentOutOfRangeException(nameof(hz));
        return One(async stop =>
        {
            if (Operation == Ic9700Operation.Satellite) await SelectBand(true, stop).ConfigureAwait(false);
            // In tenths, and unlike a frequency the highest digits come first.
            if (hz is { } tone) Must(await Write(stop, [0x1B, 0x00, .. Enumerable.Reverse(CivFrame.ToBcd((long)Math.Round(tone * 10), 3))]).ConfigureAwait(false), "The radio does not have this tone.");
            Must(await Write(stop, 0x16, 0x42, (byte)(hz is null ? 0 : 1)).ConfigureAwait(false), "The radio refuses the tone.");
            return true;
        }, cancellation);
    }

    private async Task SelectBand(bool transmit, CancellationToken stop) =>
        Must(await Write(stop, 0x07, 0xD2, (byte)(transmit ? 1 : 0)).ConfigureAwait(false), "The radio refuses to select the band.");

    private protected override Task<double> ReadFrequency(CancellationToken stop) => ReadFrequency(false, stop);
    private protected override Task WriteFrequency(long frequency, CancellationToken stop) => WriteFrequency(frequency, false, stop);
    private protected override Task WriteMode(DemodMode mode, CancellationToken stop) => WriteMode(mode, false, stop);

    // The commands 25h and 26h take the VFO: the one in use, or the other.
    private static byte Vfo(bool transmit) => (byte)(transmit ? 1 : 0);

    private async Task<double> ReadFrequency(bool transmit, CancellationToken stop)
    {
        if (Operation == Ic9700Operation.Split) return CivFrame.FromBcd(await Read(stop, 0x25, Vfo(transmit)).ConfigureAwait(false));
        if (Operation == Ic9700Operation.Satellite) await SelectBand(transmit, stop).ConfigureAwait(false);
        return await base.ReadFrequency(stop).ConfigureAwait(false);
    }

    private async Task WriteFrequency(long frequency, bool transmit, CancellationToken stop)
    {
        const string no = "The radio cannot go to this frequency.";
        var data = ToBcd(frequency);
        if (Operation == Ic9700Operation.Split)
        {
            Must(await Write(stop, [0x25, Vfo(transmit), .. data]).ConfigureAwait(false), no);
            return;
        }
        if (Operation == Ic9700Operation.Satellite)
        {
            await SelectBand(transmit, stop).ConfigureAwait(false);
            if (await Write(stop, [0x05, .. data]).ConfigureAwait(false)) return;
            // The other one may be in this band already. Swap them.
            Must(await Write(stop, 0x07, 0xB0).ConfigureAwait(false), no);
            await SelectBand(transmit, stop).ConfigureAwait(false);
        }
        Must(await Write(stop, [0x05, .. data]).ConfigureAwait(false), no);
    }

    private protected override async Task<DemodMode?> ReadMode(CancellationToken stop)
    {
        if (Operation == Ic9700Operation.Split)
        {
            var data = await Read(stop, 0x26, Vfo(false)).ConfigureAwait(false);
            return FromCode(data[0], data.Length > 1 && data[1] != 0);
        }
        if (Operation == Ic9700Operation.Satellite) await SelectBand(false, stop).ConfigureAwait(false);
        return await base.ReadMode(stop).ConfigureAwait(false);
    }

    private async Task WriteMode(DemodMode mode, bool transmit, CancellationToken stop)
    {
        if (Operation == Ic9700Operation.Split)
        {
            var (code, data) = ToCode(mode);
            // The last one is the filter, FIL1.
            Must(await Write(stop, 0x26, Vfo(transmit), code, data, 1).ConfigureAwait(false), $"The radio does not have the mode {mode}.");
            return;
        }
        if (Operation == Ic9700Operation.Satellite) await SelectBand(transmit, stop).ConfigureAwait(false);
        await base.WriteMode(mode, stop).ConfigureAwait(false);
    }
}
