using RadioLibrary.Dsp;

namespace RadioLibrary.Radio;

/// <summary>What the radios of Icom have in common: they are controlled by CI-V.</summary>
public abstract class IcomControl : RadioControl
{
    private protected const int ReplyTimeout = 1000;

    /// <summary>
    /// Takes one line about each step, for a log. Never the password or the user name. Set it before connecting. It is
    /// called on any thread.
    /// </summary>
    public Action<string>? Log { get; set; }

    /// <summary>The older radios do not know data modes and refuse them. Set it to false if one takes the command for another.</summary>
    public bool HasDataModes { get; set; } = true;

    /// <summary>The CI-V address of the radio, once it is connected.</summary>
    public abstract byte Address { get; }

    /// <summary>Sends a command of your own, for what this class does not have.</summary>
    /// <param name="command">The command and its data, as in the CI-V manual of the radio, such as 0x14, 0x03.</param>
    /// <returns>The same from the radio: the command and data, or only 0xFB for yes.</returns>
    /// <exception cref="RadioRefusedException">The radio says no.</exception>
    public Task<byte[]> SendAsync(byte[] command, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        // Those would end the frame, or begin one.
        if (command.Length == 0 || command.AsSpan().IndexOfAnyInRange((byte)0xFD, (byte)0xFE) >= 0) throw new ArgumentException("That is no CI-V command.", nameof(command));
        // Here it would not be noticed that it transmits, and has to be stopped at the end.
        if (command is [0x1C, 0x00, not 0, ..]) throw new ArgumentException($"Use {nameof(SetPttAsync)} to transmit.", nameof(command));
        return One(async stop =>
        {
            var reply = await Exchange(CivFrame.Build(command), stop).ConfigureAwait(false);
            return reply[4] == CivFrame.Rejected ? throw new RadioRefusedException("The radio refuses this command.") : reply[4..^1];
        }, cancellation);
    }

    private protected abstract Task<byte[]> Exchange(byte[] frame, CancellationToken stop);

    /// <returns>False if the radio says no.</returns>
    private protected async Task<bool> Write(CancellationToken stop, params byte[] command)
    {
        byte result = (await Exchange(CivFrame.Build(command), stop).ConfigureAwait(false))[4];
        // The late reply to a command before
        if (result is not (CivFrame.Ok or CivFrame.Rejected)) throw new TimeoutException("The radio gave another answer than expected.");
        return result == CivFrame.Ok;
    }

    /// <returns>The data after the command.</returns>
    private protected async Task<byte[]> Read(CancellationToken stop, params byte[] command)
    {
        var reply = await Exchange(CivFrame.Build(command), stop).ConfigureAwait(false);
        if (reply[4] == CivFrame.Rejected) throw new RadioRefusedException("The radio refuses this command.");
        // An error must not be taken for a value, such as for "it does not transmit".
        if (reply[4] != command[0] || reply.Length - 6 <= command.Length - 1) throw new TimeoutException("The radio gave another answer than expected.");
        return CivFrame.GetData(reply)[(command.Length - 1)..];
    }

    private protected static void Must(bool ok, string what)
    {
        if (!ok) throw new RadioRefusedException(what);
    }

    private protected static byte[] ToBcd(long frequency) =>
        frequency < 10_000_000_000 ? CivFrame.ToBcd(frequency, 5) : throw new RadioRefusedException("The radio cannot go above 10 GHz.");

    private protected override async Task<double> ReadFrequency(CancellationToken stop) => CivFrame.FromBcd(await Read(stop, 0x03).ConfigureAwait(false));

    private protected override async Task WriteFrequency(long frequency, CancellationToken stop) =>
        Must(await Write(stop, [0x05, .. ToBcd(frequency)]).ConfigureAwait(false), "The radio cannot go to this frequency.");

    private protected override async Task<DemodMode?> ReadMode(CancellationToken stop)
    {
        byte code = (await Read(stop, 0x04).ConfigureAwait(false))[0];
        bool data = false;
        if (HasDataModes && code is 0 or 1)
            try { data = (await Read(stop, 0x1A, 0x06).ConfigureAwait(false))[0] != 0; }
            catch (RadioRefusedException) { HasDataModes = false; }
        return FromCode(code, data);
    }

    private protected override async Task WriteMode(DemodMode mode, CancellationToken stop)
    {
        var (code, data) = ToCode(mode);
        Must(await Write(stop, 0x06, code).ConfigureAwait(false), $"The radio does not have the mode {mode}.");
        // The second is the filter, FIL1 for data.
        if (HasDataModes || data == 1) Must(await Write(stop, 0x1A, 0x06, data, data).ConfigureAwait(false) || data == 0, "The radio does not have data modes.");
    }

    private protected static (byte Code, byte Data) ToCode(DemodMode mode) => mode switch
    {
        DemodMode.Lsb => (0, 0), DemodMode.Usb => (1, 0), DemodMode.Am => (2, 0), DemodMode.Cw => (3, 0), DemodMode.Nfm => (5, 0),
        DemodMode.Wfm => (6, 0), DemodMode.Digl => (0, 1), DemodMode.Digu => (1, 1),
        _ => throw new RadioRefusedException($"The radio does not have the mode {mode}."),
    };

    private protected static DemodMode? FromCode(byte code, bool data) => code switch
    {
        0x00 => data ? DemodMode.Digl : DemodMode.Lsb, 0x01 => data ? DemodMode.Digu : DemodMode.Usb, 0x02 => DemodMode.Am,
        0x03 or 0x07 => DemodMode.Cw, 0x04 => DemodMode.Digl, 0x08 => DemodMode.Digu, 0x05 => DemodMode.Nfm, 0x06 => DemodMode.Wfm, _ => null,
    };

    private protected override async Task<bool> ReadPtt(CancellationToken stop) => (await Read(stop, 0x1C, 0x00).ConfigureAwait(false))[0] != 0;

    private protected override async Task WritePtt(bool transmit, CancellationToken stop) =>
        Must(await Write(stop, 0x1C, 0x00, (byte)(transmit ? 1 : 0)).ConfigureAwait(false), "The radio refuses to transmit here.");
}
