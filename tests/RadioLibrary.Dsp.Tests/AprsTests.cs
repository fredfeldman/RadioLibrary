using RadioLibrary.Demo;
using static RadioLibrary.Dsp.Tests.Signals;

namespace RadioLibrary.Dsp.Tests;

public class AprsTests
{
    private static AprsPacket Say(string text) => AprsPacket.Parse(Ax25Frame.Parse(text)!);

    private static readonly Ax25Frame Beacon = Ax25Frame.Parse("PA0ABC-9>APRS,PI1XYZ*,WIDE2-1:!5213.50N/00454.25E>088/036/A=000123 on the road")!;

    [Fact]
    public void Frames_survive_bytes_and_text()
    {
        byte[] bytes = Beacon.ToBytes();
        // The check sum over all, itself included, is always the same.
        Assert.Equal(0x0F47, Ax25Frame.Check(bytes));
        var back = Ax25Frame.FromBytes(bytes.AsSpan(0, bytes.Length - 2))!;
        Assert.Equal(Beacon.ToString(), back.ToString());
        Assert.Equal(["PI1XYZ*", "WIDE2-1"], back.Path);
        Assert.Equal("PA0ABC-9>APRS,PI1XYZ*,WIDE2-1:!5213.50N/00454.25E>088/036/A=000123 on the road", back.ToString());
        Assert.Null(Ax25Frame.FromBytes(bytes.AsSpan(0, 12)));
        Assert.Null(Ax25Frame.Parse("nothing"));
        Assert.Throws<InvalidOperationException>(() => (Beacon with { Source = "TOOLONGCALL" }).ToBytes());
        // From the definition of the check sum
        Assert.Equal(0x906E, Ax25Frame.Check("123456789"u8));
    }

    [Theory]
    [InlineData(48000, 1, 0.02)]
    [InlineData(44100, 1, 0.05)]
    [InlineData(11025, 0.4, 0.02)]
    [InlineData(48000, 2.5, 0.05)]
    public void Packets_are_read_whatever_is_done_to_the_high_tone(int rate, double tilt, double noise)
    {
        var random = new Random(5);
        var decoder = new PacketDecoder(rate);
        float[] sound = [.. new float[1000], .. SimulatedModems.Packet(Beacon, rate), .. new float[3000], .. SimulatedModems.Packet(Beacon with { Source = "PA0DEF" }, rate), .. new float[1000]];
        // The high tone weaker or stronger: a filter of the first order would do about this.
        double before = 0;
        for (int n = 0; n < sound.Length; n++)
        {
            double v = sound[n], change = (v - before) * rate / (2 * Math.PI * 1700);
            before = v;
            sound[n] = (float)((tilt == 1 ? v : tilt > 1 ? 0.3 * v + change : v - 0.45 * change) + noise * Gauss(random));
        }
        var frames = new List<Ax25Frame>();
        for (int at = 0; at < sound.Length; at += 999) frames.AddRange(decoder.Process(sound.AsSpan(at, Math.Min(999, sound.Length - at))));
        Assert.Equal(["PA0ABC-9", "PA0DEF"], frames.Select(f => f.Source));
        Assert.Equal(Beacon.Text, frames[0].Text);
    }

    [Fact]
    public void Packets_of_300_baud() =>
        Assert.Equal(Beacon.ToString(), Assert.Single(new PacketDecoder(12000, 300, 1600, 1800).Process([.. SimulatedModems.Packet(Beacon, 12000, 300, 1600, 1800), .. new float[500]])).ToString());

    [Fact]
    public void Packets_from_the_receiver_and_none_from_noise()
    {
        const int rate = 240_000;
        var sound = SimulatedModems.Packet(Beacon, rate, loud: 1);
        var random = new Random(6);
        var iq = new float[2 * rate * 4];
        double phase = 0;
        for (int n = 0; n < iq.Length / 2; n++)
        {
            bool on = n > rate && n < rate + sound.Length;
            if (on) phase += 2 * Math.PI * 3000 * sound[n - rate] / rate;
            (iq[2 * n], iq[2 * n + 1]) = ((float)((on ? 0.05 * Math.Cos(phase) : 0) + 0.01 * Gauss(random)), (float)((on ? 0.05 * Math.Sin(phase) : 0) + 0.01 * Gauss(random)));
        }
        var heard = Receive(new Receiver(rate, 48000, ReceiverSettings.For(DemodMode.Nfm)), iq);
        Assert.Equal(Beacon.ToString(), Assert.Single(new PacketDecoder(48000).Process(heard)).ToString());
    }

    [Fact]
    public void Positions()
    {
        var p = AprsPacket.Parse(Beacon);
        Assert.Equal((AprsKind.Position, "PA0ABC-9", "/>", "on the road"), (p.Kind, p.Name, p.Symbol, p.Text));
        Assert.Equal(52.225, p.Latitude, 6);
        Assert.Equal(4.904167, p.Longitude, 6);
        Assert.Equal((88, 36 * 1.852, 123 * 0.3048), (p.Course, p.Speed, p.Altitude));

        // The examples of the APRS specification 1.0.1
        p = Say("N0CALL>APRS:=4903.50N/07201.75W-Test 001234");
        Assert.Equal((49.058333, -72.029167, "/-", "Test 001234"), (Math.Round(p.Latitude, 6), Math.Round(p.Longitude, 6), p.Symbol, p.Text));
        p = Say("N0CALL>APRS:@092345z4903.50N/07201.75W>Test1234");
        Assert.Equal((49.058333, "Test1234"), (Math.Round(p.Latitude, 6), p.Text));
        p = Say("N0CALL>APRS:=/5L!!<*e7>7P[");
        Assert.Equal((49.5, -72.75, "/>"), (Math.Round(p.Latitude, 3), Math.Round(p.Longitude, 3), p.Symbol));
        Assert.Equal((88, 36.2), (p.Course, Math.Round(p.Speed / 1.852, 1)));
        p = Say("N0CALL>APRS:=/5L!!<*e7OS]S");
        Assert.Equal(10004, p.Altitude / 0.3048, 1.0);
        // Two digits left out
        Assert.Equal(49.05, Say("N0CALL>APRS:!4903.  N/07201.  W-").Latitude, 6);
    }

    [Fact]
    public void Small_trackers()
    {
        // From the specification: 33°25.64' N, 112°7.74' W, 20 knots, 251 degrees
        var p = Say("N0CALL>S32UVT:`(_fn\"Oj/");
        Assert.Equal((AprsKind.Position, "/j"), (p.Kind, p.Symbol));
        Assert.Equal(33 + 25.64 / 60, p.Latitude, 6);
        Assert.Equal(-(112 + 7.74 / 60), p.Longitude, 6);
        Assert.Equal((20 * 1.852, 251), (p.Speed, p.Course));
        // 61 m high
        Assert.Equal((61, "hello"), (Say("N0CALL>S32UVT:`(_fn\"Oj/]\"4T}hello").Altitude, Say("N0CALL>S32UVT:`(_fn\"Oj/]\"4T}hello").Text));
    }

    [Fact]
    public void Objects_messages_status_and_weather()
    {
        var p = Say("N0CALL>APRS:;LEADER   *092345z4903.50N/07201.75W>088/036");
        Assert.Equal((AprsKind.Object, "LEADER", false, 88), (p.Kind, p.Name, p.IsGone, p.Course));
        Assert.True(Say("N0CALL>APRS:;LEADER   _092345z4903.50N/07201.75W>").IsGone);
        p = Say("N0CALL>APRS:)AID #2!4903.50N/07201.75WA");
        Assert.Equal((AprsKind.Object, "AID #2", "/A"), (p.Kind, p.Name, p.Symbol));
        p = Say("N0CALL>APRS::WU2Z     :Testing{003");
        Assert.Equal((AprsKind.Message, "WU2Z", "Testing", "003"), (p.Kind, p.Addressee, p.Text, p.MessageId));
        Assert.Equal("ack003", Say("N0CALL>APRS::KB2ICI-14:ack003").Text);
        p = Say("N0CALL>APRS:>092345zNet Control Center");
        Assert.Equal((AprsKind.Status, "Net Control Center"), (p.Kind, p.Text));
        p = Say("N0CALL>APRS:!4903.50N/07201.75W_220/004g005t077r000p000P000h50b09900wRSW");
        Assert.Equal((AprsKind.Weather, 25, 50, 990, 220, "wRSW"), (p.Kind, Math.Round(p.Weather!.Temperature, 6), p.Weather.Humidity, p.Weather.Pressure, p.Weather.WindDirection, p.Text));
        Assert.Equal(-7 / 1.8 - 32 / 1.8, Say("N0CALL>APRS:_10090556c220s004g005t-07r000p000P000h50b09900wRSW").Weather!.Temperature, 6);
        Assert.Equal("KB1ABC", Say("N0CALL>APRS:}KB1ABC>APRS,TCPIP,N0CALL*:>hi").Name);
    }

    [Fact]
    public void Whatever_comes_in_does_no_harm()
    {
        var random = new Random(7);
        string kinds = "!=/@;):>_T`'}";
        for (int n = 0; n < 200_000; n++)
        {
            string text = kinds[random.Next(kinds.Length)] + new string([.. Enumerable.Range(0, random.Next(45)).Select(_ => (char)(random.Next(4) == 0 ? random.Next(256) : random.Next(33, 91)))]);
            var p = AprsPacket.Parse(Beacon with { Destination = "S32U6T", Content = System.Text.Encoding.Latin1.GetBytes(text) });
            if (!double.IsNaN(p.Latitude)) Assert.True(Math.Abs(p.Latitude) <= 90 && Math.Abs(p.Longitude) <= 180, text);
            _ = p.Frame.ToString();
        }
    }
}
