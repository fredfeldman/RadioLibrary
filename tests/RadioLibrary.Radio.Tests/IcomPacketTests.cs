using System.Buffers.Binary;
using System.Text;
using RadioLibrary.Radio;

namespace RadioLibrary.Tests;

/// <summary>The packets of the Icom network protocol and the CI-V frames, without a network.</summary>
public class IcomPacketTests
{
    [Fact]
    public void Header_is_little_endian()
    {
        var packet = IcomPacket.Build(IcomPacketType.Ping, 0x01020304, 0xAABBCCDD, 0x1234);
        Assert.Equal([0x10, 0, 0, 0, 7, 0, 0x34, 0x12, 4, 3, 2, 1, 0xDD, 0xCC, 0xBB, 0xAA], packet);
        Assert.Equal(IcomPacketType.Ping, IcomPacket.GetPacketType(packet));
        Assert.Equal(0x1234, IcomPacket.GetSequence(packet));
        Assert.Equal(0x01020304u, IcomPacket.GetSendId(packet));
        Assert.Equal(0xAABBCCDDu, IcomPacket.GetReceiveId(packet));
    }

    [Fact]
    public void User_name_and_password_are_encoded_by_position()
    {
        Assert.Equal([0x38, 0x2B, .. new byte[14]], IcomPacket.Encode("aa"));
        Assert.Equal(0x47, IcomPacket.Encode("~~")[1]);
        Assert.Equal(0x47, IcomPacket.Encode(" ")[0]);
        Assert.Equal(16, IcomPacket.Encode(new string('x', 40)).Length);
        Assert.All(IcomPacket.Encode(""), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Login_and_token_have_their_fields_in_place()
    {
        var login = IcomPacket.BuildLogin(1, 2, 0x0102, 0xBEEF, "user", "pass", "SHACK");
        Assert.Equal(0x80, login.Length);
        Assert.Equal(0x70u, BinaryPrimitives.ReadUInt32BigEndian(login.AsSpan(0x10)));
        Assert.Equal(1, login[0x14]);
        Assert.Equal(0, login[0x15]);
        Assert.Equal(0x0102, BinaryPrimitives.ReadUInt16BigEndian(login.AsSpan(0x16)));
        Assert.Equal(0xBEEF, BinaryPrimitives.ReadUInt16LittleEndian(login.AsSpan(0x1A)));
        Assert.Equal(IcomPacket.Encode("user"), login[0x40..0x50]);
        Assert.Equal(IcomPacket.Encode("pass"), login[0x50..0x60]);
        Assert.Equal("SHACK", Encoding.ASCII.GetString(login, 0x60, 5));

        var token = IcomPacket.BuildToken(1, 2, IcomPacket.RenewToken, 3, 7, 0xCAFEBABE);
        Assert.Equal(0x40, token.Length);
        Assert.Equal(5, token[0x15]);
        Assert.Equal(0xCAFEBABEu, BinaryPrimitives.ReadUInt32LittleEndian(token.AsSpan(0x1C)));
        Assert.Equal(0x0798, BinaryPrimitives.ReadUInt16BigEndian(token.AsSpan(0x24)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50003)]
    public void Sound_to_the_radio_is_never_enabled(int audioPort)
    {
        var packet = IcomPacket.BuildConnInfo(1, 2, 3, 4, 5, "IC-9700", "user", 50002, audioPort);
        Assert.Equal(0x90, packet.Length);
        Assert.Equal("IC-9700", Encoding.ASCII.GetString(packet, 0x40, 7));
        Assert.Equal(audioPort == 0 ? 0 : 1, packet[0x70]);
        Assert.Equal(0, packet[0x71]);
        Assert.Equal(50002u, BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(0x7C)));
        Assert.Equal((uint)audioPort, BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(0x80)));
    }

    [Fact]
    public void Answers_are_recognized()
    {
        var login = IcomPacket.Build(IcomPacketType.Data, 1, 2, 0, 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0x30), IcomPacket.WrongPasswordError);
        Assert.Equal(IcomPacket.WrongPasswordError, IcomPacket.ParseLoginResponse(login)!.Error);
        Assert.Null(IcomPacket.ParseStatus(login));
        // The list of lost packets may have any size.
        Assert.Null(IcomPacket.ParseLoginResponse(IcomPacket.Build(IcomPacketType.Retransmit, 1, 2, 0, 0x60)));
        // Our own request is no answer.
        Assert.Null(IcomPacket.ParseTokenResponse(IcomPacket.BuildToken(1, 2, 5, 3, 4, 5)));

        var name = IcomPacket.Build(IcomPacketType.Data, 1, 2, 0, 0xA8);
        Encoding.ASCII.GetBytes("IC-9700").CopyTo(name, 0x52);
        Assert.Equal("IC-9700", IcomPacket.ParseRadioName(name));
    }

    [Fact]
    public void Commands_come_out_of_their_packets()
    {
        byte[] frame = CivFrame.Build(0x03);
        Assert.Equal(frame, IcomPacket.ParseCivData(IcomPacket.BuildCivData(1, 2, 3, frame)).ToArray());
        Assert.Empty(IcomPacket.ParseCivData(IcomPacket.BuildOpenClose(1, 2, 3, true)).ToArray());
        Assert.Empty(IcomPacket.ParseCivData(IcomPacket.Build(IcomPacketType.Data, 1, 2)).ToArray());
    }

    [Fact]
    public void Frequencies_have_the_lowest_digits_first()
    {
        Assert.Equal([0x50, 0x34, 0x12, 0x96, 0x12], CivFrame.ToBcd(1_296_123_450, 5));
        Assert.Equal(1_296_123_450, CivFrame.FromBcd(CivFrame.ToBcd(1_296_123_450, 5)));
    }

    [Fact]
    public void Frames_are_put_together_from_pieces()
    {
        var buffer = new List<byte> { 0x12, 0xFE };
        Assert.Null(CivFrame.Extract(buffer));
        buffer.AddRange([0xFE, 0xFE, 0xE0, 0xA2, 0xFB]);
        Assert.Null(CivFrame.Extract(buffer));
        buffer.AddRange([0xFD, 0xFE, 0xFE, 0xE0, 0xA2, 0xFA, 0xFD, 0xFE]);
        Assert.Equal([0xFE, 0xFE, 0xE0, 0xA2, 0xFB, 0xFD], CivFrame.Extract(buffer)!);
        Assert.Equal(0xFA, CivFrame.Extract(buffer)![4]);
        Assert.Null(CivFrame.Extract(buffer));
        Assert.Equal([0xFE], buffer);
    }

    [Fact]
    public void Lost_packets_are_asked_for_until_they_come()
    {
        var tracker = new ReceiveTracker();
        Assert.True(tracker.Add(10));
        Assert.True(tracker.Add(13));
        Assert.Equal([11, 12], tracker.GetMissing());
        Assert.True(tracker.Add(12));
        Assert.False(tracker.Add(12));
        for (int i = 1; i < ReceiveTracker.MaxRequests; i++) Assert.Equal([11], tracker.GetMissing());
        Assert.Empty(tracker.GetMissing());
    }

    [Theory]
    [InlineData(0xFFFF, 1)]
    [InlineData(1000, 5000)]
    [InlineData(5000, 1)]
    public void A_new_beginning_is_no_loss(int from, int to)
    {
        var tracker = new ReceiveTracker();
        tracker.Add((ushort)from);
        Assert.True(tracker.Add((ushort)to));
        Assert.Empty(tracker.GetMissing());
    }

    [Theory]
    [InlineData("1,2,4,5,3", "1,2,3,4,5")]
    [InlineData("1,3,4,5,6,7,8,9,10,11,12,13,2,14", "1,3,4,5,6,7,8,9,10,11,12,13,14")]
    [InlineData("65534,1,65535,2", "65534,65535,1,2")]
    [InlineData("1,3,900,901,5,6", "1,3,900,901,5,6")]
    public void Sound_is_put_in_order(string received, string played)
    {
        var reorderer = new AudioReorderer();
        var result = received.Split(',').Select(ushort.Parse).SelectMany(s => reorderer.Add(s, BitConverter.GetBytes(s))).Select(b => BitConverter.ToUInt16(b));
        Assert.Equal(played, string.Join(",", result));
        Assert.Equal([-1f, 0.5f], IcomAudioStream.ToFloat([0x00, 0x80, 0x00, 0x40]));
    }
}
