using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace RadioLibrary.Radio;

// the Type field in the header of every packet
internal enum IcomPacketType : ushort
{
    // keep-alive packets, and all packets that carry data
    Data = 0,
    Retransmit = 1,
    AreYouThere = 3,
    IAmHere = 4,
    Disconnect = 5,
    AreYouReady = 6,
    Ping = 7,
}

// The packets of the Icom network protocol, the same that RS-BA1 uses. There are three UDP streams: control (port 50001),
// CI-V (50002) and audio (50003).
//
// Ported from NineTether, https://github.com/fredfeldman/My9700, whose author has studied the protocol in the source
// code of wfview (GPL-3.0), https://gitlab.com/eliggett/wfview
//
// Header, little-endian: length (4 bytes), type (2), sequence number (2), id of the sender (4), id of the receiver (4)
internal static class IcomPacket
{
    public const int HeaderSize = 0x10;
    public const int PingSize = 0x15;
    public const int DataHeaderSize = 0x15;
    public const int OpenCloseSize = 0x16;
    public const int AudioHeaderSize = 0x18;
    public const int TokenSize = 0x40;
    public const int StatusSize = 0x50;
    public const int LoginResponseSize = 0x60;
    public const int LoginSize = 0x80;
    public const int ConnInfoSize = 0x90;
    public const int CapabilitiesSize = 0x42;
    public const int RadioCapabilitiesSize = 0x66;

    public const byte RemoveToken = 1;
    public const byte RenewToken = 5;

    // error codes in the login response and in the status packet
    public const uint WrongPasswordError = 0xFEFFFFFF;
    public const uint RefusedError = 0xFFFFFFFF;
    public const uint AudioRefusedError = 0xFFFFFFFC;

    // 16-bit PCM, one channel
    public const byte AudioCodec = 4;
    public const int AudioSamplingRate = 48000;
    private const int AudioLatencyMs = 150;

    // ── Header ──

    public static byte[] Build(IcomPacketType type, uint sendId, uint receiveId, ushort sequence = 0, int size = HeaderSize)
    {
        var packet = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, (uint)size);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4), (ushort)type);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6), sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), sendId);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), receiveId);
        return packet;
    }

    public static IcomPacketType GetPacketType(ReadOnlySpan<byte> packet) => (IcomPacketType)BinaryPrimitives.ReadUInt16LittleEndian(packet[4..]);
    public static ushort GetSequence(ReadOnlySpan<byte> packet) => BinaryPrimitives.ReadUInt16LittleEndian(packet[6..]);
    public static uint GetSendId(ReadOnlySpan<byte> packet) => BinaryPrimitives.ReadUInt32LittleEndian(packet[8..]);
    public static uint GetReceiveId(ReadOnlySpan<byte> packet) => BinaryPrimitives.ReadUInt32LittleEndian(packet[12..]);

    public static void SetSequence(byte[] packet, ushort sequence)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6), sequence);
    }

    private static bool IsData(ReadOnlySpan<byte> packet, int size)
    {
        return packet.Length == size && GetPacketType(packet) != IcomPacketType.Retransmit;
    }

    // ── Login and token ──

    // most fields are little-endian, but the payload size, the inner sequence and the ports are big-endian
    private static byte[] BuildAuth(int size, uint sendId, uint receiveId, byte requestType, ushort innerSequence, ushort tokenRequest, uint token)
    {
        var packet = Build(IcomPacketType.Data, sendId, receiveId, 0, size);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0x10), (uint)(size - HeaderSize));
        packet[0x14] = 1;
        packet[0x15] = requestType;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0x16), innerSequence);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0x1A), tokenRequest);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x1C), token);
        return packet;
    }

    public static byte[] BuildLogin(uint sendId, uint receiveId, ushort innerSequence, ushort tokenRequest, string userName, string password, string computerName)
    {
        var packet = BuildAuth(LoginSize, sendId, receiveId, 0, innerSequence, tokenRequest, 0);
        Encode(userName).CopyTo(packet, 0x40);
        Encode(password).CopyTo(packet, 0x50);
        WriteText(packet, 0x60, 16, computerName);
        return packet;
    }

    public static byte[] BuildToken(uint sendId, uint receiveId, byte requestType, ushort innerSequence, ushort tokenRequest, uint token)
    {
        var packet = BuildAuth(TokenSize, sendId, receiveId, requestType, innerSequence, tokenRequest, token);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0x24), 0x0798);
        return packet;
    }

    // Tells the radio on which local ports the CI-V and audio streams are. With the audio port 0 the audio is off.
    // Audio from the computer to the radio is never enabled
    public static byte[] BuildConnInfo(uint sendId, uint receiveId, ushort innerSequence, ushort tokenRequest, uint token,
        string radioName, string userName, int civPort, int audioPort)
    {
        var packet = BuildAuth(ConnInfoSize, sendId, receiveId, 3, innerSequence, tokenRequest, token);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0x27), 0x8010);
        WriteText(packet, 0x40, 32, radioName);
        Encode(userName).CopyTo(packet, 0x60);

        if (audioPort != 0)
        {
            packet[0x70] = 1;
            packet[0x72] = AudioCodec;
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0x74), AudioSamplingRate);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0x84), AudioLatencyMs);
        }

        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0x7C), (uint)civPort);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0x80), (uint)audioPort);
        packet[0x88] = 1;
        return packet;
    }

    public record LoginResponse(ushort TokenRequest, uint Token, uint Error);

    public static LoginResponse? ParseLoginResponse(ReadOnlySpan<byte> packet)
    {
        if (!IsData(packet, LoginResponseSize)) return null;
        return new(BinaryPrimitives.ReadUInt16LittleEndian(packet[0x1A..]), BinaryPrimitives.ReadUInt32LittleEndian(packet[0x1C..]),
            BinaryPrimitives.ReadUInt32LittleEndian(packet[0x30..]));
    }

    // Error is 0 if the radio did what was requested
    public record TokenResponse(byte RequestType, uint Error);

    public static TokenResponse? ParseTokenResponse(ReadOnlySpan<byte> packet)
    {
        if (!IsData(packet, TokenSize) || packet[0x14] != 2) return null;
        return new(packet[0x15], BinaryPrimitives.ReadUInt32LittleEndian(packet[0x30..]));
    }

    public record Status(uint Error, bool IsDisconnected, int CivPort, int AudioPort);

    public static Status? ParseStatus(ReadOnlySpan<byte> packet)
    {
        if (!IsData(packet, StatusSize)) return null;
        return new(BinaryPrimitives.ReadUInt32LittleEndian(packet[0x30..]), packet[0x40] == 1,
            BinaryPrimitives.ReadUInt16BigEndian(packet[0x42..]), BinaryPrimitives.ReadUInt16BigEndian(packet[0x46..]));
    }

    // the computer that is using the radio, the name is empty if there is none
    public record Usage(string ComputerName, IPAddress Address);

    public static Usage? ParseUsage(ReadOnlySpan<byte> packet)
    {
        if (!IsData(packet, ConnInfoSize)) return null;
        bool isBusy = BinaryPrimitives.ReadUInt32LittleEndian(packet[0x60..]) != 0;
        return new(isBusy ? ReadText(packet.Slice(0x64, 16)) : "", new IPAddress(packet.Slice(0x84, 4)));
    }

    // the name of the radio, it is asked for by this name
    public static string? ParseRadioName(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < CapabilitiesSize + RadioCapabilitiesSize) return null;
        if ((packet.Length - CapabilitiesSize) % RadioCapabilitiesSize != 0) return null;
        if (GetPacketType(packet) == IcomPacketType.Retransmit) return null;

        string name = ReadText(packet.Slice(CapabilitiesSize + 0x10, 32));
        return name == "" ? null : name;
    }

    // ── CI-V data ──

    public static byte[] BuildOpenClose(uint sendId, uint receiveId, ushort civSequence, bool open)
    {
        var packet = Build(IcomPacketType.Data, sendId, receiveId, 0, OpenCloseSize);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0x10), 0x01C0);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0x13), civSequence);
        packet[0x15] = (byte)(open ? 4 : 0);
        return packet;
    }

    public static byte[] BuildCivData(uint sendId, uint receiveId, ushort civSequence, ReadOnlySpan<byte> data)
    {
        var packet = Build(IcomPacketType.Data, sendId, receiveId, 0, DataHeaderSize + data.Length);
        packet[0x10] = 0xC1;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0x11), (ushort)data.Length);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0x13), civSequence);
        data.CopyTo(packet.AsSpan(DataHeaderSize));
        return packet;
    }

    // empty if there is no CI-V data in the packet
    public static ReadOnlySpan<byte> ParseCivData(ReadOnlySpan<byte> packet)
    {
        if (packet.Length <= DataHeaderSize || GetPacketType(packet) == IcomPacketType.Retransmit) return default;
        if (BinaryPrimitives.ReadUInt16LittleEndian(packet[0x11..]) != packet.Length - DataHeaderSize) return default;

        // the size field of the open and close packets happens to have the right value
        if (packet.Length == OpenCloseSize && packet[0x10] == 0xC0) return default;

        return packet[DataHeaderSize..];
    }

    // ── Text ──

    // the table that the user name and password are encoded with
    private static readonly byte[] CodeTable = Convert.FromHexString(
        "475D4C42662023464E57453D67766041" + "6239592D687E7C657D4929727378216E" +
        "5A5E4A3E712C2A543C3A634F43752779" + "5B3570486B566F34326C30616D7B2F4B" +
        "64382B2E50403F55333725772426746A" + "28534D69225C443136583B7A515F5200");

    // this is not encryption, the password can be read from the packet: never write these packets to a log
    public static byte[] Encode(string text)
    {
        var result = new byte[16];
        var bytes = Encoding.ASCII.GetBytes(text);

        for (int i = 0; i < Math.Min(bytes.Length, result.Length); i++)
        {
            int position = bytes[i] + i;
            if (position > 126) position = 32 + position % 127;
            result[i] = position < 32 ? (byte)0 : CodeTable[position - 32];
        }

        return result;
    }

    private static void WriteText(byte[] packet, int offset, int size, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        Array.Copy(bytes, 0, packet, offset, Math.Min(bytes.Length, size));
    }

    private static string ReadText(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }
}
