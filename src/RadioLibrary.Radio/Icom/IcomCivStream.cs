using System.Net;

namespace RadioLibrary.Radio;

// The CI-V stream: carries the commands and replies
internal class IcomCivStream : IcomStream
{
    private const int HandshakeTimeout = 5000;
    private const int OpenPeriod = 100;

    // no replies for this long: open the stream again, and then give up
    public int ReopenAfter = 2000;
    public int LostAfter = 10_000;

    public CivExchange Civ { get; }

    private int CivSequence = -1;
    private volatile bool IsOpen;
    private volatile bool HasData;
    private long LastCommandTime;
    private long UnansweredSince;

    public IcomCivStream(IPEndPoint remoteEndPoint, uint localId, IcomLog log) : base(remoteEndPoint, localId, log)
    {
        Civ = new(SendCommand, log);
    }

    private ushort NextCivSequence() => (ushort)Interlocked.Increment(ref CivSequence);

    public async Task OpenAsync(CancellationToken token)
    {
        await HandshakeAsync(HandshakeTimeout, token).ConfigureAwait(false);
        IsOpen = true;

        // the radio often misses the first request
        AddTimer(OpenPeriod, () => { if (!HasData) SendOpenClose(true); }, 0);
        AddTimer(500, CheckReplies);
    }

    private void SendOpenClose(bool open)
    {
        SendNumbered(IcomPacket.BuildOpenClose(LocalId, RemoteId, NextCivSequence(), open));
    }

    private void SendCommand(byte[] command)
    {
        long now = Environment.TickCount64;
        Interlocked.Exchange(ref LastCommandTime, now);
        Interlocked.CompareExchange(ref UnansweredSince, now, 0);
        SendNumbered(IcomPacket.BuildCivData(LocalId, RemoteId, NextCivSequence(), command));
    }

    // The control stream may be fine when this one is not. One command without a reply is not an error
    private void CheckReplies()
    {
        long since = Interlocked.Read(ref UnansweredSince);
        long unanswered = since == 0 ? 0 : Interlocked.Read(ref LastCommandTime) - since;

        if (SilenceMs > LostAfter || unanswered > LostAfter) ReportLost(new("The radio does not reply to the CI-V commands"));
        else if (unanswered > ReopenAfter) HasData = false;
    }

    protected override void OnPacket(IcomPacketType type, ushort sequence, byte[] packet)
    {
        if (type == IcomPacketType.Disconnect)
        {
            ReportLost(new("The radio has closed the CI-V connection"));
            return;
        }

        var data = IcomPacket.ParseCivData(packet);
        if (data.IsEmpty) return;

        HasData = true;
        Interlocked.Exchange(ref UnansweredSince, 0);
        Civ.Receive(data);
    }

    protected override void SendGoodbye()
    {
        if (IsOpen) SendOpenClose(false);
    }
}

// The audio stream, only from the radio to the computer.
internal class IcomAudioStream(IPEndPoint remoteEndPoint, uint localId, IcomLog log) : IcomStream(remoteEndPoint, localId, log)
{
    private const int HandshakeTimeout = 5000;

    private readonly AudioReorderer Reorderer = new();
    protected override int RetransmitPeriod => 20;

    // raised on a worker thread
    public event Action<float[]>? AudioReceived;

    public Task OpenAsync(CancellationToken token) => HandshakeAsync(HandshakeTimeout, token);

    protected override void OnPacket(IcomPacketType type, ushort sequence, byte[] packet)
    {
        if (type != IcomPacketType.Data) return;

        // the keep-alive packets have no audio, but they are numbered
        var audio = packet.Length > IcomPacket.AudioHeaderSize ? packet[IcomPacket.AudioHeaderSize..] : null;
        foreach (var bytes in Reorderer.Add(sequence, audio)) AudioReceived?.Invoke(ToFloat(bytes));
    }

    public static float[] ToFloat(byte[] bytes)
    {
        var samples = new float[bytes.Length / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = (short)(bytes[2 * i] | bytes[2 * i + 1] << 8) / 32768f;
        return samples;
    }
}
