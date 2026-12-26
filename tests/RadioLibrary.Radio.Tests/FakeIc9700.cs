using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RadioLibrary.Radio;

namespace RadioLibrary.Tests;

// A simulated IC-9700 on this computer: login, CI-V commands, audio, sending the lost packets again. It misbehaves on request
internal sealed class FakeIc9700 : IDisposable
{
    private const uint RadioId = 99;
    private const uint Token = 0x9D8C7B6A;

    // how it is set up
    public string UserName = "user", Password = "secret";
    public byte CivAddress = 0xA2, Model = 0xA2;
    public string? BusyWith;
    public bool RefuseAudio, UsesOtherPorts, HasAutoRepeater = true;
    public int AudioPackets;
    public HashSet<int> LostAudio = new();
    public volatile bool IgnoreCiv, IgnoreAll;
    public int LoseCivReplies;

    // what has happened
    public int Logins, Logouts, SentAgain;
    public volatile bool IsInUse;
    public readonly ConcurrentQueue<string> Commands = new();

    // the state of the radio
    public readonly long[] Frequency = [145_900_000, 435_000_000];
    public readonly byte[] Mode = [5, 5], DataMode = new byte[2];
    public int Band;
    public bool IsSatellite, IsSplit, IsTransmitting, IsToneOn;
    public string Tone = "";
    public int TimesKeyed;

    private readonly Stream Control, Civ, Audio;
    private readonly CancellationTokenSource Stopping = new();
    public ushort ControlPort => (ushort)((IPEndPoint)Control.Udp.Client.LocalEndPoint!).Port;
    public ushort CivPort => (ushort)((IPEndPoint)Civ.Udp.Client.LocalEndPoint!).Port;
    public ushort AudioPort => (ushort)((IPEndPoint)Audio.Udp.Client.LocalEndPoint!).Port;

    private sealed class Stream
    {
        public readonly UdpClient Udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly Dictionary<ushort, byte[]> Sent = new();
        private ushort NextSequence = 1;
        public IPEndPoint? Peer;
        public uint PeerId;

        public Stream() { if (OperatingSystem.IsWindows()) Udp.Client.IOControl(unchecked((int)0x9800000C), new byte[4], null); }

        public void Send(byte[] packet, IcomPacketType type, ushort sequence)
        {
            IcomPacket.Build(type, RadioId, PeerId, sequence, packet.Length).AsSpan(0, IcomPacket.HeaderSize).CopyTo(packet);
            BinaryPrimitives.WriteUInt32LittleEndian(packet, (uint)packet.Length);
            if (Peer != null) Udp.Send(packet, packet.Length, Peer);
        }

        public void SendNumbered(byte[] packet, bool lose = false)
        {
            lock (Sent)
            {
                ushort sequence = NextSequence++;
                Sent[sequence] = packet;
                if (!lose) Send(packet, IcomPacketType.Data, sequence);
            }
        }

        public bool SendAgain(ushort sequence)
        {
            lock (Sent)
            {
                if (!Sent.TryGetValue(sequence, out var packet)) return false;
                Send(packet, IcomPacketType.Data, sequence);
                return true;
            }
        }
    }

    public FakeIc9700()
    {
        Control = new();
        Civ = new();
        Audio = new();
        foreach (var stream in new[] { Control, Civ, Audio }) _ = Task.Run(() => ReceiveAsync(stream));
    }

    public Ic9700Address Address => new("127.0.0.1", UserName, Password)
    {
        ControlPort = ControlPort, CivPort = UsesOtherPorts ? 50002 : CivPort, AudioPort = UsesOtherPorts ? 50003 : AudioPort,
    };

    public void CloseConnection()
    {
        IsInUse = false;
        Control.Send(new byte[IcomPacket.HeaderSize], IcomPacketType.Disconnect, 0);
    }

    // the operator turns the dial knob
    public void Tune(int band, long frequency) => Frequency[band] = frequency;

    private async Task ReceiveAsync(Stream stream)
    {
        while (!Stopping.IsCancellationRequested)
            try
            {
                var result = await stream.Udp.ReceiveAsync(Stopping.Token);
                if (IgnoreAll) continue;
                stream.Peer = result.RemoteEndPoint;
                stream.PeerId = IcomPacket.GetSendId(result.Buffer);
                Process(stream, result.Buffer);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
    }

    private void Process(Stream stream, byte[] packet)
    {
        ushort sequence = IcomPacket.GetSequence(packet);

        switch (IcomPacket.GetPacketType(packet))
        {
            case IcomPacketType.AreYouThere:
                stream.Send(new byte[IcomPacket.HeaderSize], IcomPacketType.IAmHere, 0);
                return;

            case IcomPacketType.AreYouReady:
                stream.Send(new byte[IcomPacket.HeaderSize], IcomPacketType.AreYouReady, 1);
                if (stream == Audio) _ = Task.Run(SendAudioAsync);
                return;

            case IcomPacketType.Ping when packet[0x10] == 0:
                packet[0x10] = 1;
                stream.Send(packet, IcomPacketType.Ping, sequence);
                return;

            case IcomPacketType.Retransmit:
                var numbers = packet.Length == IcomPacket.HeaderSize ? [sequence] :
                    Enumerable.Range(0, (packet.Length - 16) / 4).Select(i => BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(16 + i * 4))).ToArray();
                foreach (ushort number in numbers) if (stream.SendAgain(number)) Interlocked.Increment(ref SentAgain);
                return;

            case IcomPacketType.Data when stream == Control: ProcessControl(packet); return;
            case IcomPacketType.Data when stream == Civ: ProcessCiv(packet); return;
        }
    }

    private void ProcessControl(byte[] packet)
    {
        if (packet.Length == IcomPacket.LoginSize)
        {
            Interlocked.Increment(ref Logins);
            bool ok = packet[0x40..0x50].SequenceEqual(IcomPacket.Encode(UserName)) && packet[0x50..0x60].SequenceEqual(IcomPacket.Encode(Password));

            var reply = new byte[IcomPacket.LoginResponseSize];
            packet.AsSpan(0x1A, 2).CopyTo(reply.AsSpan(0x1A));
            BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(0x1C), ok ? Token : 0);
            BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(0x30), ok ? 0 : IcomPacket.WrongPasswordError);
            Control.SendNumbered(reply);
        }

        else if (packet.Length == IcomPacket.ConnInfoSize)
        {
            bool audio = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(0x80)) != 0;
            bool isBusy = BusyWith != null || IsInUse;
            uint error = isBusy ? IcomPacket.RefusedError : audio && RefuseAudio ? IcomPacket.AudioRefusedError : 0;
            if (error == 0) IsInUse = true;

            var status = new byte[IcomPacket.StatusSize];
            BinaryPrimitives.WriteUInt32LittleEndian(status.AsSpan(0x30), error);
            BinaryPrimitives.WriteUInt16BigEndian(status.AsSpan(0x42), CivPort);
            BinaryPrimitives.WriteUInt16BigEndian(status.AsSpan(0x46), AudioPort);
            Control.SendNumbered(status);

            // the real radio also sends this after the status
            if (BusyWith != null)
            {
                var usage = new byte[IcomPacket.ConnInfoSize];
                usage[0x60] = 1;
                Encoding.ASCII.GetBytes(BusyWith).CopyTo(usage, 0x64);
                new byte[] { 192, 168, 1, 77 }.CopyTo(usage, 0x84);
                Control.SendNumbered(usage);
            }
        }

        else if (packet.Length == IcomPacket.TokenSize && BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(0x1C)) == Token)
        {
            if (packet[0x15] == IcomPacket.RemoveToken) { IsInUse = false; Interlocked.Increment(ref Logouts); }
            var reply = new byte[IcomPacket.TokenSize];
            reply[0x14] = 2;
            reply[0x15] = packet[0x15];
            Control.SendNumbered(reply);
        }
    }

    private async Task SendAudioAsync()
    {
        for (int i = 1; i <= AudioPackets; i++)
        {
            var packet = new byte[IcomPacket.AudioHeaderSize + 20];
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(IcomPacket.AudioHeaderSize), (short)i);
            Audio.SendNumbered(packet, LostAudio.Contains(i));
            await Task.Delay(5);
        }
    }

    // ── CI-V ──

    private void ProcessCiv(byte[] packet)
    {
        var command = IcomPacket.ParseCivData(packet).ToArray();
        if (command.Length == 0 || IgnoreCiv) return;

        if (command[2] != CivAddress && !(command[2] == 0 && command[4] == 0x19)) return;
        if (command[4] == 0x19 && Model == 0) return;

        var reply = Execute(command[4], CivFrame.GetData(command));
        var frame = CivFrame.BuildFor(CivFrame.Controller, CivAddress, reply);
        bool lose = command[4] != 0x19 && LoseCivReplies > 0;
        if (lose) LoseCivReplies--;

        // a change of the settings that nobody has asked for, and a keep-alive packet after which the loss is noticed
        Civ.SendNumbered(IcomPacket.BuildCivData(0, 0, 0, CivFrame.BuildFor(0, CivAddress, 0x00, 1, 2, 3, 4, 5)));
        Civ.SendNumbered(IcomPacket.BuildCivData(0, 0, 0, frame), lose);
        Civ.SendNumbered(new byte[IcomPacket.HeaderSize]);
    }

    private byte[] Execute(byte command, byte[] data)
    {
        string text = $"{command:X2} {Convert.ToHexString(data)}".Trim();
        if (command != 0x19) Commands.Enqueue(text);

        byte[] ok = [CivFrame.Ok], rejected = [CivFrame.Rejected];
        int vfo = data.Length > 0 && IsSplit ? data[0] & 1 : 0;

        switch (command)
        {
            case 0x19: return [0x19, 0x00, Model];
            case 0x03: return [0x03, .. CivFrame.ToBcd(Frequency[Band], 5)];
            case 0x04: return [0x04, Mode[Band], 1];
            case 0x05: return SetFrequency(Band, data) ? ok : rejected;
            case 0x06 when data[0] == 6: return rejected;
            case 0x06: Mode[Band] = data[0]; return ok;
            case 0x07 when data[0] == 0xD2: Band = data[1]; return ok;
            case 0x07 when data[0] == 0xB0: (Frequency[0], Frequency[1]) = (Frequency[1], Frequency[0]); return ok;
            case 0x0F: IsSplit = data[0] == 1; return ok;
            case 0x16 when data[0] == 0x42: IsToneOn = data[1] == 1; return ok;
            case 0x16 when data[0] == 0x59: return rejected;
            case 0x16 when data[0] == 0x5A: IsSatellite = data[1] == 1; return ok;
            case 0x1A when data[0] == 0x05: return HasAutoRepeater ? ok : rejected;
            case 0x1A when data is [0x06]: return [0x1A, 0x06, DataMode[Band], 1];
            case 0x1A when data[0] == 0x06: DataMode[Band] = data[1]; return ok;
            case 0x1B: Tone = Convert.ToHexString(data[1..]); return ok;
            case 0x1C when data.Length == 1: return [0x1C, 0x00, (byte)(IsTransmitting ? 1 : 0)];
            case 0x1C:
                if (data[1] == 1 && !IsTransmitting) TimesKeyed++;
                IsTransmitting = data[1] == 1;
                return ok;
            case 0x25 when data.Length == 1: return [0x25, data[0], .. CivFrame.ToBcd(Frequency[vfo], 5)];
            case 0x25: Frequency[vfo] = CivFrame.FromBcd(data.AsSpan(1)); return ok;
            case 0x26 when data.Length == 1: return [0x26, data[0], Mode[vfo], DataMode[vfo], 1];
            case 0x26: Mode[vfo] = data[1]; DataMode[vfo] = data[2]; return ok;
            default: return rejected;
        }
    }

    // in the satellite mode, the main and sub receivers cannot be on the same band
    private bool SetFrequency(int band, byte[] data)
    {
        long frequency = CivFrame.FromBcd(data);
        if (IsSatellite && frequency / 100_000_000 == Frequency[1 - band] / 100_000_000) return false;
        Frequency[band] = frequency;
        return true;
    }

    public void Dispose()
    {
        Stopping.Cancel();
        foreach (var stream in new[] { Control, Civ, Audio }) stream.Udp.Dispose();
    }
}
