using System.Diagnostics.CodeAnalysis;
using RadioLibrary.Dsp;

namespace RadioLibrary.Radio;

/// <summary>The radio has understood, and does not do it: it has no such mode, or cannot go to this frequency.</summary>
public sealed class RadioRefusedException(string message) : RadioException(message);

/// <summary>
/// Controls a radio: frequency, mode and transmitting (CAT). The same for every radio, so that an app needs to be written once.
/// </summary>
/// <remarks>
/// The methods may be called from any thread, and are done one after the other. Besides what each tells, they throw
/// <see cref="RadioException"/> if the connection is lost, and <see cref="TimeoutException"/> if there was no answer this
/// one time. A display that follows the radio is simpler with a <see cref="RadioMonitor"/>.
/// </remarks>
public abstract class RadioControl : IAsyncDisposable
{
    private readonly SemaphoreSlim _one = new(1, 1);
    // It transmits because we have told it to.
    private volatile bool _keyed;

    /// <summary>For the user.</summary>
    public abstract string Name { get; }

    public abstract bool IsConnected { get; }

    /// <summary>Connects, if it is not yet. If the connection was lost while it transmitted, it stops transmitting.</summary>
    /// <exception cref="RadioException">It cannot, and why.</exception>
    public Task ConnectAsync(CancellationToken cancellation = default) => One(async stop =>
    {
        if (IsConnected) return true;
        await Close().ConfigureAwait(false);
        try
        {
            await Open(stop).ConfigureAwait(false);
            await Unkey().ConfigureAwait(false);
        }
        catch
        {
            await Close().ConfigureAwait(false);
            throw;
        }
        return true;
    }, cancellation, false);

    /// <summary>Disconnects. If the radio transmits because of <see cref="SetPttAsync"/>, it stops.</summary>
    public Task DisconnectAsync() => One(async _ =>
    {
        if (IsConnected) await Unkey().ConfigureAwait(false);
        await Close().ConfigureAwait(false);
        return true;
    }, default, false);

    /// <summary>In Hz.</summary>
    public Task<double> GetFrequencyAsync(CancellationToken cancellation = default) => One(ReadFrequency, cancellation);

    /// <param name="frequency">In Hz.</param>
    /// <exception cref="RadioRefusedException">The radio cannot go there.</exception>
    public Task SetFrequencyAsync(double frequency, CancellationToken cancellation = default)
    {
        if (!(frequency is > 0 and < 1e12)) throw new ArgumentOutOfRangeException(nameof(frequency));
        return One(async stop => { await WriteFrequency((long)Math.Round(frequency), stop).ConfigureAwait(false); return true; }, cancellation);
    }

    /// <returns>Null if the radio is in a mode that this library does not have, such as D-STAR.</returns>
    public Task<DemodMode?> GetModeAsync(CancellationToken cancellation = default) => One(ReadMode, cancellation);

    /// <exception cref="RadioRefusedException">The radio does not have this mode.</exception>
    public Task SetModeAsync(DemodMode mode, CancellationToken cancellation = default) =>
        One(async stop => { await WriteMode(mode, stop).ConfigureAwait(false); return true; }, cancellation);

    /// <summary>Whether it transmits, no matter why.</summary>
    public Task<bool> GetPttAsync(CancellationToken cancellation = default) => One(ReadPtt, cancellation);

    /// <summary>Transmits, or stops that. It also stops when it is disconnected here, but not if this program crashes.</summary>
    /// <exception cref="RadioRefusedException">The radio does not transmit here.</exception>
    public Task SetPttAsync(bool transmit, CancellationToken cancellation = default) => One(async stop =>
    {
        // The radio may have heard it even if no answer comes.
        bool before = _keyed;
        if (transmit) _keyed = true;
        try { await WritePtt(transmit, stop).ConfigureAwait(false); }
        catch (RadioRefusedException) when (transmit) { _keyed = before; throw; }
        if (!transmit) _keyed = false;
        return true;
    }, cancellation);

    private async Task Unkey()
    {
        for (int i = 0; i < 3 && _keyed; i++)
            try
            {
                await WritePtt(false, default).ConfigureAwait(false);
                _keyed = false;
            }
            catch (TimeoutException) { }
            catch (RadioException) { return; }
    }

    private protected async Task<T> One<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellation, bool needsConnection = true)
    {
        await _one.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (needsConnection && !IsConnected) ThrowLost();
            return await action(cancellation).ConfigureAwait(false);
        }
        finally { _one.Release(); }
    }

    [DoesNotReturn]
    private protected virtual void ThrowLost() => throw new RadioException($"{Name} is not connected.");

    private protected abstract Task Open(CancellationToken stop);
    private protected abstract Task Close();
    private protected abstract Task<double> ReadFrequency(CancellationToken stop);
    private protected abstract Task WriteFrequency(long frequency, CancellationToken stop);
    private protected abstract Task<DemodMode?> ReadMode(CancellationToken stop);
    private protected abstract Task WriteMode(DemodMode mode, CancellationToken stop);
    private protected abstract Task<bool> ReadPtt(CancellationToken stop);
    private protected abstract Task WritePtt(bool transmit, CancellationToken stop);

    public virtual async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
