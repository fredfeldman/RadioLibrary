using System.Globalization;

namespace RadioLibrary.Dsp;

public enum AprsKind
{
    /// <summary>None of the others, or it makes no sense.</summary>
    Other,
    /// <summary>Where the station is.</summary>
    Position,
    /// <summary>Where something else is, named by <see cref="AprsPacket.Name"/>.</summary>
    Object,
    /// <summary>A text for one station, or that it was received.</summary>
    Message,
    Status,
    Weather,
    Telemetry,
}

/// <summary>What the weather station of an <see cref="AprsPacket"/> measures. NaN is not known.</summary>
/// <param name="Temperature">In °C.</param>
/// <param name="Humidity">In %.</param>
/// <param name="Pressure">In hPa.</param>
/// <param name="WindDirection">In degrees, from where it comes.</param>
/// <param name="WindSpeed">In km/h.</param>
/// <param name="Gust">In km/h.</param>
/// <param name="Rain">In mm, during the last hour.</param>
public sealed record AprsWeather(double Temperature, double Humidity, double Pressure, double WindDirection, double WindSpeed, double Gust, double Rain);

/// <summary>What a packet of APRS says.</summary>
public sealed record AprsPacket
{
    private const double Knot = 1.852, Mile = 1.609344, Foot = 0.3048;

    public required Ax25Frame Frame { get; init; }
    public AprsKind Kind { get; init; }

    /// <summary>The station, or the name of the object.</summary>
    public required string Name { get; init; }

    /// <summary>In degrees, north is positive. NaN if it says nothing about it.</summary>
    public double Latitude { get; init; } = double.NaN;
    /// <summary>In degrees, east is positive.</summary>
    public double Longitude { get; init; } = double.NaN;
    /// <summary>In degrees from north.</summary>
    public double Course { get; init; } = double.NaN;
    /// <summary>In km/h.</summary>
    public double Speed { get; init; } = double.NaN;
    /// <summary>In m.</summary>
    public double Altitude { get; init; } = double.NaN;

    /// <summary>Two characters for the picture on a map: the table, and the place in it. "/>" is a car. Empty if there is none.</summary>
    public string Symbol { get; init; } = "";

    /// <summary>The object is there no more.</summary>
    public bool IsGone { get; init; }

    /// <summary>For whom a message is.</summary>
    public string? Addressee { get; init; }
    /// <summary>The number of a message, by which the other tells that it was received.</summary>
    public string? MessageId { get; init; }

    /// <summary>The text of a message or status, or what else is said.</summary>
    public string Text { get; init; } = "";

    public AprsWeather? Weather { get; init; }

    /// <summary>Reads a packet. What makes no sense is <see cref="AprsKind.Other"/>.</summary>
    public static AprsPacket Parse(Ax25Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        string text = frame.Text.TrimEnd('\r', '\n');
        // Passed on from the internet: the packet is inside.
        if (text.StartsWith('}') && Ax25Frame.Parse(text[1..]) is { } inner && !inner.Text.StartsWith('}')) return Parse(inner);
        var other = new AprsPacket { Frame = frame, Name = frame.Source, Text = text };
        if (text.Length == 0 || frame.Control != 0x03) return other;
        return text[0] switch
        {
            '!' or '=' => Position(other, text[1..], AprsKind.Position),
            '/' or '@' when text.Length > 8 => Position(other, text[8..], AprsKind.Position),
            ';' when text.Length > 18 => Position(other with { Name = text[1..10].Trim(), IsGone = text[10] == '_' }, text[18..], AprsKind.Object),
            ')' => Item(other, text),
            ':' when text.Length > 10 && text[10] == ':' => Message(other, text),
            '>' => other with { Kind = AprsKind.Status, Text = HasTime(text, 1) ? text[8..] : text[1..] },
            '_' when text.Length > 9 => WithWeather(other with { Kind = AprsKind.Weather, Text = "" }, text[9..]),
            'T' when text.StartsWith("T#", StringComparison.Ordinal) => other with { Kind = AprsKind.Telemetry },
            '`' or '\'' => MicE(other, text),
            _ => other,
        } ?? other;
    }

    private static bool HasTime(string text, int at) => text.Length >= at + 7 && text[at + 6] is 'z' or 'h' or '/' && text.AsSpan(at, 6).IndexOfAnyExceptInRange('0', '9') < 0;

    private static AprsPacket? Item(AprsPacket p, string text)
    {
        int end = text.IndexOfAny(['!', '_'], 1);
        return end is < 4 or > 10 ? null : Position(p with { Name = text[1..end].Trim(), IsGone = text[end] == '_' }, text[(end + 1)..], AprsKind.Object);
    }

    private static AprsPacket Message(AprsPacket p, string text)
    {
        string content = text[11..];
        string? id = null;
        int brace = content.LastIndexOf('{');
        if (brace >= 0 && content.Length - brace is > 1 and <= 6) (content, id) = (content[..brace], content[(brace + 1)..]);
        return p with { Kind = AprsKind.Message, Addressee = text[1..10].Trim(), Text = content, MessageId = id };
    }

    private static AprsPacket? Position(AprsPacket p, string text, AprsKind kind)
    {
        p = p with { Kind = kind };
        if (text.Length >= 19 && (char.IsAsciiDigit(text[0]) || text[0] == ' '))
        {
            // 4903.50N/07201.75W> with spaces for what is left out on purpose
            if (Degrees(text[..8], 2, 'N', 'S') is not { } latitude || Degrees(text[9..18], 3, 'E', 'W') is not { } longitude) return null;
            p = p with { Latitude = latitude, Longitude = longitude, Symbol = $"{text[8]}{text[18]}" };
            text = text[19..];
            if (p.Symbol[1] == '_') return WithWeather(p with { Text = "" }, text);
            if (text.Length >= 7 && text[3] == '/' && Number(text, 0, 3) is var course and >= 0 and <= 360 && Number(text, 4, 3) is var speed and >= 0)
            {
                p = p with { Course = course == 0 ? double.NaN : course % 360, Speed = speed * Knot };
                text = text[7..];
            }
            return WithComment(p, text);
        }
        if (text.Length < 13) return null;
        for (int n = 1; n < 9; n++) if (text[n] is < '!' or > '{') return null;
        p = p with { Latitude = 90 - Base91(text, 1, 4) / 380926.0, Longitude = -180 + Base91(text, 5, 4) / 190463.0, Symbol = $"{text[0]}{text[9]}" };
        int c = text[10] - 33, s = text[11] - 33, type = text[12] - 33;
        if (text[10] != ' ')
        {
            if ((type & 0x18) == 0x10) p = p with { Altitude = Math.Pow(1.002, c * 91 + s) * Foot };
            else if (c is >= 0 and < 90) p = p with { Course = c * 4 % 360, Speed = (Math.Pow(1.08, s) - 1) * Knot };
        }
        return p.Symbol[1] == '_' ? WithWeather(p with { Text = "" }, text[13..]) : WithComment(p, text[13..]);
    }

    private static double? Degrees(string text, int whole, char plus, char minus)
    {
        char side = char.ToUpperInvariant(text[^1]);
        string number = text[..^1].Replace(' ', '0');
        if (side != plus && side != minus || number[whole + 2] != '.' || Number(number, 0, whole) is not (>= 0 and var degrees)
            || !double.TryParse(number.AsSpan(whole), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double minutes) || minutes >= 60) return null;
        double value = degrees + minutes / 60;
        return value > (whole == 2 ? 90 : 180) ? null : side == plus ? value : -value;
    }

    /// <summary>Digits only, or -1.</summary>
    private static int Number(string text, int at, int length) =>
        at + length <= text.Length && int.TryParse(text.AsSpan(at, length), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : -1;

    private static int Base91(string text, int at, int length)
    {
        int value = 0;
        for (int n = 0; n < length; n++) value = value * 91 + text[at + n] - 33;
        return value;
    }

    private static AprsPacket WithComment(AprsPacket p, string text)
    {
        int at = text.IndexOf("/A=", StringComparison.Ordinal);
        if (at >= 0 && at + 9 <= text.Length && int.TryParse(text.AsSpan(at + 3, 6), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int feet))
            (p, text) = (p with { Altitude = feet * Foot }, text.Remove(at, 9));
        return p with { Text = text.Trim() };
    }

    /// <summary>A letter before each value, and dots for what is not known. The wind may come first, as a course and speed.</summary>
    private static AprsPacket WithWeather(AprsPacket p, string text)
    {
        double direction = double.NaN, speed = double.NaN, gust = double.NaN, temperature = double.NaN, humidity = double.NaN, pressure = double.NaN, rain = double.NaN;
        int at = 0;
        if (text.Length >= 7 && text[3] == '/')
        {
            if (Number(text, 0, 3) is var d and >= 0) direction = d % 360;
            if (Number(text, 4, 3) is var s and >= 0) speed = s * Mile;
            at = 7;
        }
        while (at < text.Length)
        {
            int length = text[at] switch { 'c' or 's' or 'g' or 't' or 'r' or 'p' or 'P' or 'l' or 'L' => 3, 'h' => 2, 'b' => 5, _ => 0 };
            if (length == 0 || at + 1 + length > text.Length || text.AsSpan(at + 1, length).IndexOfAnyExcept("0123456789-. ") >= 0) break;
            bool known = int.TryParse(text.AsSpan(at + 1, length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value);
            if (known)
                switch (text[at])
                {
                    case 'c': direction = value % 360; break;
                    case 's': speed = value * Mile; break;
                    case 'g': gust = value * Mile; break;
                    case 't': temperature = (value - 32) / 1.8; break;
                    case 'r': rain = value * 0.254; break;
                    case 'h': humidity = value == 0 ? 100 : value; break;
                    case 'b': pressure = value / 10.0; break;
                }
            at += 1 + length;
        }
        return p with { Kind = p.Kind == AprsKind.Object ? AprsKind.Object : AprsKind.Weather, Weather = new(temperature, humidity, pressure, direction, speed, gust, rain), Text = text[at..].Trim() };
    }

    /// <summary>The short form of small trackers: the latitude is in the address, and the rest in bytes.</summary>
    private static AprsPacket? MicE(AprsPacket p, string text)
    {
        string to = p.Frame.Destination.Split('-')[0];
        if (to.Length != 6 || text.Length < 9) return null;
        Span<int> digits = stackalloc int[6];
        for (int n = 0; n < 6; n++)
        {
            char c = to[n];
            digits[n] = c switch { >= '0' and <= '9' => c - '0', >= 'A' and <= 'J' => c - 'A', >= 'P' and <= 'Y' => c - 'P', 'K' or 'L' or 'Z' => 0, _ => -1 };
            if (digits[n] < 0) return null;
        }
        double latitude = digits[0] * 10 + digits[1] + (digits[2] * 10 + digits[3] + digits[4] / 10.0 + digits[5] / 100.0) / 60;
        if (to[3] < 'P') latitude = -latitude;
        int degrees = text[1] - 28 + (to[4] >= 'P' ? 100 : 0), minutes = text[2] - 28, hundredths = text[3] - 28;
        if (degrees is >= 180 and <= 189) degrees -= 80;
        else if (degrees is >= 190 and <= 199) degrees -= 190;
        if (minutes >= 60) minutes -= 60;
        double longitude = degrees + (minutes + hundredths / 100.0) / 60;
        if (degrees < 0 || minutes < 0 || hundredths is < 0 or > 99 || longitude > 180 || Math.Abs(latitude) > 90) return null;
        if (to[5] >= 'P') longitude = -longitude;
        int s = text[4] - 28, d = text[5] - 28, e = text[6] - 28, speed = s * 10 + d / 10, course = d % 10 * 100 + e;
        if (speed >= 800) speed -= 800;
        if (course >= 400) course -= 400;
        p = p with
        {
            Kind = AprsKind.Position, Latitude = latitude, Longitude = longitude, Symbol = $"{text[8]}{text[7]}",
            Speed = speed >= 0 ? speed * Knot : double.NaN, Course = course is > 0 and <= 360 ? course % 360 : double.NaN,
        };
        string rest = text[9..];
        // First may come a sign for the make of the radio.
        if (rest.Length > 0 && rest[0] is '>' or ']' or '`' or '\'') rest = rest[1..];
        if (rest.Length >= 4 && rest[3] == '}' && rest[..3].All(c => c is >= '!' and <= '{'))
            (p, rest) = (p with { Altitude = Base91(rest, 0, 3) - 10000 }, rest[4..]);
        return WithComment(p, rest) with { Altitude = p.Altitude };
    }
}
