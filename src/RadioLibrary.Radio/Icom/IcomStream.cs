using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace RadioLibrary.Radio;

// What the three UDP streams have in common: handshake, numbering of the packets, keep-alive packets, pings, and sending
// the lost packets again in both directions. Follows the icomUdpBase class of wfview
internal abstract class IcomStream : IAsyncDisposable
{
    private const int SentBufferSize = 500;
    private const int IdlePeriod = 100;
    private const int PingPeriod = 500;
    private const int AreYouTherePeriod = 500;

    // without this, a "port unreachable" reply breaks the next receive operation on Windows
    private const int SIO_UDP_CONNRESET = unchecked((int)0x9800000C);

    protected readonly IcomLog Log;
    protected readonly uint LocalId;
    protected volatile uint RemoteId;
    public IPEndPoint RemoteEndPoint;

    private readonly UdpClient Udp;
    private readonly ReceiveTracker Received = new();
    private readonly object sendLock = new();
    private readonly Dictionary<ushort, byte[]> Sent = new();
    private readonly Queue<ushort> SentOrder = new();
    private ushort NextSequence = 1;
    private ushort PingSequence;
    private long LastSentTime;
    private long LastReceivedTime = Environment.TickCount64;

    private readonly CancellationTokenSource Stopping = new();
    private readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<System.Threading.Timer> Timers = new();
    private Task? ReceiveTask;
    private int isDisposed;
    private int isLost;

    protected bool IsDisposed => Volatile.Read(ref isDisposed) != 0;
    public int LocalPort => ((IPEndPoint)Udp.Client.LocalEndPoint!).Port;
    protected long SilenceMs => Environment.TickCount64 - Interlocked.Read(ref LastReceivedTime);

    // audio must be requested again sooner, or it will be too late to play it
    protected virtual int RetransmitPeriod => 100;

    // raised once, on a worker thread
    public event Action<RadioException>? Lost;

    protected IcomStream(IPEndPoint remoteEndPoint, uint localId, IcomLog log)
    {
        RemoteEndPoint = remoteEndPoint;
        LocalId = localId;
        Log = log;

        Udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        Udp.Client.ReceiveBufferSize = 1 << 18;
        if (OperatingSystem.IsWindows()) Udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[4], null);
    }

    protected void ReportLost(RadioException error)
    {
        if (IsDisposed || Interlocked.Exchange(ref isLost, 1) != 0) return;
        Lost?.Invoke(error);
    }

    // exceptions in a timer would close the program
    protected void AddTimer(int period, Action action, int? delay = null)
    {
        void Run(object? state)
        {
            if (IsDisposed) return;
            try { action(); } catch (Exception ex) { Log.Info($"Error in {GetType().Name}: {ex.Message}"); }
        }

        lock (Timers)
            if (!IsDisposed) Timers.Add(new System.Threading.Timer(Run, null, delay ?? period, period));
    }

    // ── Handshake ──

    protected async Task HandshakeAsync(int timeout, CancellationToken token)
    {
        ReceiveTask = Task.Run(ReceiveAsync, CancellationToken.None);

        AddTimer(AreYouTherePeriod, () =>
        {
            if (RemoteId == 0) Send(IcomPacket.Build(IcomPacketType.AreYouThere, LocalId, 0));
            else if (!Ready.Task.IsCompleted) Send(IcomPacket.Build(IcomPacketType.AreYouReady, LocalId, RemoteId, 1));
        }, 0);

        await Ready.Task.WaitAsync(TimeSpan.FromMilliseconds(timeout), token).ConfigureAwait(false);

        AddTimer(IdlePeriod, SendIdle);
        AddTimer(PingPeriod, SendPing);
        AddTimer(RetransmitPeriod, RequestMissing);
    }

    // ── Receive ──

    private async Task ReceiveAsync()
    {
        while (!Stopping.IsCancellationRequested)
            try
            {
                var result = await Udp.ReceiveAsync(Stopping.Token).ConfigureAwait(false);
                if (result.RemoteEndPoint.Address.Equals(RemoteEndPoint.Address)) ProcessPacket(result.Buffer);
            }
            catch (Exception) when (Stopping.IsCancellationRequested) { }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { }
            catch (SocketException ex)
            {
                ReportLost(new($"Network error: {ex.Message}"));
                return;
            }
            catch (Exception ex)
            {
                // a packet that makes no sense
                Log.Info($"Error in {GetType().Name}: {ex.Message}");
            }
    }

    private void ProcessPacket(byte[] packet)
    {
        if (packet.Length < IcomPacket.HeaderSize) return;

        uint receiveId = IcomPacket.GetReceiveId(packet);
        if (receiveId != 0 && receiveId != LocalId) return;

        Interlocked.Exchange(ref LastReceivedTime, Environment.TickCount64);
        ushort sequence = IcomPacket.GetSequence(packet);
        var type = IcomPacket.GetPacketType(packet);

        switch (type)
        {
            case IcomPacketType.Ping when packet.Length == IcomPacket.PingSize:
                ProcessPing(packet, sequence);
                return;

            case IcomPacketType.Retransmit:
                ProcessRetransmitRequest(packet, sequence);
                return;

            case IcomPacketType.IAmHere when packet.Length == IcomPacket.HeaderSize:
                RemoteId = IcomPacket.GetSendId(packet);
                Send(IcomPacket.Build(IcomPacketType.AreYouReady, LocalId, RemoteId, 1));
                return;

            case IcomPacketType.AreYouReady when packet.Length == IcomPacket.HeaderSize:
                Ready.TrySetResult();
                return;

            case IcomPacketType.Data when !Received.Add(sequence):
                return;
        }

        OnPacket(type, sequence, packet);
    }

    protected abstract void OnPacket(IcomPacketType type, ushort sequence, byte[] packet);

    private void ProcessPing(byte[] packet, ushort sequence)
    {
        // a ping from the radio, reply with the same time stamp
        if (packet[0x10] == 0)
        {
            var reply = IcomPacket.Build(IcomPacketType.Ping, LocalId, RemoteId, sequence, IcomPacket.PingSize);
            reply[0x10] = 1;
            packet.AsSpan(0x11, 4).CopyTo(reply.AsSpan(0x11));
            Send(reply);
        }

        // the reply to our ping
        else lock (sendLock)
            if (sequence == PingSequence) PingSequence++;
    }

    // one number in the header, or a list of them after the header
    private void ProcessRetransmitRequest(byte[] packet, ushort sequence)
    {
        if (packet.Length == IcomPacket.HeaderSize)
            SendAgain(sequence);
        else
            for (int i = IcomPacket.HeaderSize; i + 1 < packet.Length; i += 2)
                SendAgain(BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(i)));
    }

    private void RequestMissing()
    {
        var missing = Received.GetMissing();
        if (missing.Length == 0) return;

        if (missing.Length == 1)
        {
            Send(IcomPacket.Build(IcomPacketType.Retransmit, LocalId, RemoteId, missing[0]));
            return;
        }

        // pairs of the first and last number
        var packet = IcomPacket.Build(IcomPacketType.Retransmit, LocalId, RemoteId, 0, IcomPacket.HeaderSize + missing.Length * 4);
        for (int i = 0; i < missing.Length * 2; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(IcomPacket.HeaderSize + i * 2), missing[i / 2]);
        Send(packet);
    }

    // ── Send ──

    // gives a number to the packet and keeps it, the radio may request it again
    protected void SendNumbered(byte[] packet)
    {
        lock (sendLock)
        {
            IcomPacket.SetSequence(packet, NextSequence);
            if (SentOrder.Count >= SentBufferSize) Sent.Remove(SentOrder.Dequeue());
            Sent[NextSequence] = packet;
            SentOrder.Enqueue(NextSequence);
            NextSequence++;

            Interlocked.Exchange(ref LastSentTime, Environment.TickCount64);
            Send(packet);
        }
    }

    private void SendAgain(ushort sequence)
    {
        byte[]? packet;
        lock (sendLock) Sent.TryGetValue(sequence, out packet);
        Send(packet ?? IcomPacket.Build(IcomPacketType.Data, LocalId, RemoteId, sequence));
    }

    private void SendIdle()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref LastSentTime) >= IdlePeriod)
            SendNumbered(IcomPacket.Build(IcomPacketType.Data, LocalId, RemoteId));
    }

    private void SendPing()
    {
        ushort sequence;
        lock (sendLock) sequence = PingSequence;

        var packet = IcomPacket.Build(IcomPacketType.Ping, LocalId, RemoteId, sequence, IcomPacket.PingSize);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x11), (uint)DateTime.Now.TimeOfDay.TotalMilliseconds);
        Send(packet);
    }

    // a send error is not reported: if the network is down, nothing will be received either
    private void Send(byte[] packet)
    {
        try { Udp.Send(packet, packet.Length, RemoteEndPoint); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }

    // ── IAsyncDisposable ──

    // the last packets of the stream, before the Disconnect packet
    protected virtual void SendGoodbye() { }

    public virtual async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref isDisposed, 1) != 0) return;

        lock (Timers)
            foreach (var timer in Timers) timer.Dispose();

        if (RemoteId != 0)
        {
            SendGoodbye();
            Send(IcomPacket.Build(IcomPacketType.Disconnect, LocalId, RemoteId));
        }

        Stopping.Cancel();
        Udp.Dispose();
        if (ReceiveTask != null) await ReceiveTask.ConfigureAwait(false);
        Stopping.Dispose();
    }
}
