using System.Net;

namespace RadioLibrary.Radio;

// The control stream: login, renewal of the session token, logout. The radio accepts one user at a time, so the token
// must be removed at the end, otherwise the radio stays busy for a while.
internal class IcomControlStream(IPEndPoint remoteEndPoint, uint localId, IcomLog log) : IcomStream(remoteEndPoint, localId, log)
{
    private const int HandshakeTimeout = 5000;
    private const int LoginTimeout = 8000;
    private const int RadioNameTimeout = 300;
    private const int StatusTimeout = 2000;
    private const int LogoutTimeout = 500;

    private const string DefaultRadioName = "IC-9700";

    // the radio sends pings twice a second
    public int LostAfter = 10_000;
    public int RenewPeriod = 60_000;

    private readonly string ComputerName = Environment.MachineName.Length > 16 ? Environment.MachineName[..16] : Environment.MachineName;
    private readonly ushort TokenRequest = (ushort)Random.Shared.Next(0x1000, 0xFFFF);
    private int InnerSequence = 0x2F;
    private uint Token;
    private volatile bool IsLoggedIn;
    private volatile string OtherUser = "";

    private readonly TaskCompletionSource<IcomPacket.LoginResponse> LoginResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> RadioName = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<IcomPacket.Status> Status = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource TokenRemoved = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private ushort NextInnerSequence() => (ushort)Interlocked.Increment(ref InnerSequence);

    // ── Login ──

    // Returns the status packet, with the ports that the radio uses, or null if there was none.
    // The audio port is 0 if the audio is not needed
    public async Task<IcomPacket.Status?> LoginAsync(string userName, string password, int civPort, int audioPort, CancellationToken token)
    {
        try { await HandshakeAsync(HandshakeTimeout, token).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            throw new RadioException($"No answer from the radio at {RemoteEndPoint}. Check the address, and that Network Control is ON in the radio");
        }

        SendNumbered(IcomPacket.BuildLogin(LocalId, RemoteId, NextInnerSequence(), TokenRequest, userName, password, ComputerName));

        IcomPacket.LoginResponse response;
        try { response = await LoginResponse.Task.WaitAsync(TimeSpan.FromMilliseconds(LoginTimeout), token).ConfigureAwait(false); }
        catch (TimeoutException) { throw new RadioException("The radio did not reply to the login"); }

        if (response.Error == IcomPacket.WrongPasswordError) throw new RadioException("The radio did not accept the user name or password") { CanRetry = false };
        if (response.Token == 0) throw new RadioException($"Login failed, error 0x{response.Error:X8}");

        Token = response.Token;
        IsLoggedIn = true;
        Log.Info("Logged in");

        AddTimer(RenewPeriod, () => { if (IsLoggedIn) SendToken(IcomPacket.RenewToken); });
        AddTimer(1000, CheckSilence);

        string radioName = DefaultRadioName;
        try { radioName = await RadioName.Task.WaitAsync(TimeSpan.FromMilliseconds(RadioNameTimeout), token).ConfigureAwait(false); }
        catch (TimeoutException) { }

        SendNumbered(IcomPacket.BuildConnInfo(LocalId, RemoteId, NextInnerSequence(), TokenRequest, Token, radioName, userName, civPort, audioPort));

        IcomPacket.Status status;
        try { status = await Status.Task.WaitAsync(TimeSpan.FromMilliseconds(StatusTimeout), token).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }

        if (status.Error == IcomPacket.RefusedError)
        {
            // the name of the other user may come after the status
            await Task.Delay(250, token).ConfigureAwait(false);
            throw GetBusyError();
        }

        return status;
    }

    // the radio may ignore us without telling why
    public bool IsUsedByOther => OtherUser != "";

    public RadioException GetBusyError()
    {
        return new(IsUsedByOther ? $"The radio is in use by {OtherUser}" :
            "The radio is busy. Another program may be connected to it, or the previous connection has not expired yet");
    }

    private void SendToken(byte requestType)
    {
        SendNumbered(IcomPacket.BuildToken(LocalId, RemoteId, requestType, NextInnerSequence(), TokenRequest, Token));
    }

    private void CheckSilence()
    {
        if (SilenceMs > LostAfter) ReportLost(new("The connection to the radio is lost"));
    }

    // ── Receive ──

    protected override void OnPacket(IcomPacketType type, ushort sequence, byte[] packet)
    {
        if (type == IcomPacketType.Disconnect)
            ReportLost(new("The radio has closed the connection"));

        else if (IcomPacket.ParseLoginResponse(packet) is { } login)
        {
            if (login.Error == IcomPacket.WrongPasswordError || login.TokenRequest == TokenRequest) LoginResponse.TrySetResult(login);
        }

        else if (IcomPacket.ParseTokenResponse(packet) is { } token)
        {
            if (token.RequestType == IcomPacket.RemoveToken) TokenRemoved.TrySetResult();
            else if (token.RequestType == IcomPacket.RenewToken && token.Error != 0) ReportLost(new("The radio has ended the session"));
        }

        else if (IcomPacket.ParseStatus(packet) is { } status)
        {
            if (Status.TrySetResult(status)) return;

            // later changes of the status
            if (status.Error == IcomPacket.RefusedError) ReportLost(GetBusyError());
            else if (status.Error == 0 && status.IsDisconnected) ReportLost(new("The radio has closed the connection"));
        }

        else if (IcomPacket.ParseUsage(packet) is { } usage)
        {
            // when we are connected, this is our own name
            bool isOther = usage.ComputerName != "" && !usage.ComputerName.Equals(ComputerName, StringComparison.OrdinalIgnoreCase);
            OtherUser = isOther ? $"{usage.ComputerName} ({usage.Address})" : "";
        }

        else if (IcomPacket.ParseRadioName(packet) is { } name)
            RadioName.TrySetResult(name);
    }

    // ── IAsyncDisposable ──

    public override async ValueTask DisposeAsync()
    {
        if (IsLoggedIn)
        {
            IsLoggedIn = false;
            SendToken(IcomPacket.RemoveToken);

            // wait for the reply, so that this packet can be sent again if it is lost
            if (SilenceMs < 2000)
                try { await TokenRemoved.Task.WaitAsync(TimeSpan.FromMilliseconds(LogoutTimeout)).ConfigureAwait(false); } catch (TimeoutException) { }

            Log.Info("Logged out");
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }
}
