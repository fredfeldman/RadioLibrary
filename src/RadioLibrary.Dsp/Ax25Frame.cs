using System.Text;

namespace RadioLibrary.Dsp;

/// <summary>A packet of the kind radio amateurs send: who, to whom, by which stations, and what.</summary>
public sealed record Ax25Frame
{
    /// <summary>The call of who sends it, such as "PA0ABC-9".</summary>
    public required string Source { get; init; }

    /// <summary>For whom it is. With APRS it names the program instead, or is a part of the position.</summary>
    public required string Destination { get; init; }

    /// <summary>The digipeaters. Those that have passed it on already end with *.</summary>
    public IReadOnlyList<string> Path { get; init; } = [];

    /// <summary>3 is a packet for all, without a connection.</summary>
    public byte Control { get; init; } = 0x03;

    /// <summary>What the content is. 240 is just text.</summary>
    public byte Protocol { get; init; } = 0xF0;

    public ReadOnlyMemory<byte> Content { get; init; }

    /// <summary>The content as text, one character for each byte.</summary>
    public string Text => Encoding.Latin1.GetString(Content.Span);

    /// <summary>As programs for packet radio write it: "PA0ABC-9>APRS,WIDE1-1*:text".</summary>
    public override string ToString()
    {
        var text = new StringBuilder($"{Source}>{Destination}");
        // The star is written once, after the last that has passed it on.
        int last = Path.ToList().FindLastIndex(p => p.EndsWith('*'));
        for (int n = 0; n < Path.Count; n++) text.Append(',').Append(Path[n].TrimEnd('*')).Append(n == last ? "*" : "");
        text.Append(':');
        foreach (char c in Text) if (c is >= ' ' and not (char)127) text.Append(c); else if (c is not ('\r' or '\n')) text.Append($"<0x{(int)c:x2}>");
        return text.ToString();
    }

    /// <summary>Reads what <see cref="ToString"/> writes, and what APRS servers send. Null if it is no packet.</summary>
    public static Ax25Frame? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int colon = text.IndexOf(':'), arrow = text.IndexOf('>');
        if (arrow < 1 || colon < arrow + 2) return null;
        var parts = text[(arrow + 1)..colon].Split(',');
        int last = Array.FindLastIndex(parts, p => p.EndsWith('*'));
        return new()
        {
            Source = text[..arrow], Destination = parts[0], Content = Encoding.Latin1.GetBytes(text[(colon + 1)..]),
            Path = [.. parts.Select((p, n) => n > 0 && n <= last ? p.TrimEnd('*') + "*" : p).Skip(1)],
        };
    }

    /// <summary>Reads the bytes between two flags, without the two check bytes. Null if they make no sense.</summary>
    public static Ax25Frame? FromBytes(ReadOnlySpan<byte> bytes)
    {
        var calls = new List<string>();
        int at = 0;
        for (bool more = true; more; at += 7)
        {
            if (at + 7 > bytes.Length || calls.Count == 10) return null;
            var call = new StringBuilder();
            for (int n = 0; n < 6; n++)
            {
                byte b = bytes[at + n];
                char c = (char)(b >> 1);
                if ((b & 1) != 0 || c != ' ' && !char.IsAsciiLetterOrDigit(c)) return null;
                if (c != ' ') call.Append(c);
            }
            byte end = bytes[at + 6];
            int number = end >> 1 & 15;
            if (number > 0) call.Append('-').Append(number);
            if (calls.Count >= 2 && end >= 0x80) call.Append('*');
            calls.Add(call.ToString());
            more = (end & 1) == 0;
        }
        if (calls.Count < 2 || calls[1].Length == 0 || at >= bytes.Length) return null;
        byte control = bytes[at++];
        // Only packets with content say of what kind it is.
        bool hasContent = (control & 1) == 0 || (control & 0xEF) == 0x03;
        if (hasContent && at >= bytes.Length) return null;
        byte protocol = hasContent ? bytes[at++] : (byte)0;
        return new() { Destination = calls[0], Source = calls[1], Path = [.. calls.Skip(2)], Control = control, Protocol = protocol, Content = bytes[at..].ToArray() };
    }

    /// <summary>What goes between two flags, with the two check bytes at the end.</summary>
    public byte[] ToBytes()
    {
        var bytes = new List<byte>();
        string[] calls = [Destination, Source, .. Path];
        if (calls.Length > 10) throw new InvalidOperationException("At most eight digipeaters.");
        for (int c = 0; c < calls.Length; c++)
        {
            string call = calls[c].TrimEnd('*');
            int dash = call.IndexOf('-'), number = 0;
            if (dash >= 0 && !int.TryParse(call[(dash + 1)..], out number) || number is < 0 or > 15) throw new InvalidOperationException($"{call} is no call.");
            string name = dash < 0 ? call : call[..dash];
            if (name.Length is 0 or > 6 || !name.All(char.IsAsciiLetterOrDigit)) throw new InvalidOperationException($"{call} is no call.");
            foreach (char l in name.ToUpperInvariant().PadRight(6)) bytes.Add((byte)(l << 1));
            bytes.Add((byte)(0x60 | number << 1 | (c == calls.Length - 1 ? 1 : 0) | (c == 0 || calls[c].EndsWith('*') ? 0x80 : 0)));
        }
        bytes.Add(Control);
        bytes.Add(Protocol);
        bytes.AddRange(Content.Span);
        int check = Check([.. bytes]);
        bytes.Add((byte)check);
        bytes.Add((byte)(check >> 8));
        return [.. bytes];
    }

    /// <summary>CRC-16 as in X.25.</summary>
    internal static int Check(ReadOnlySpan<byte> bytes)
    {
        int crc = 0xFFFF;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int n = 0; n < 8; n++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0x8408 : crc >> 1;
        }
        return crc ^ 0xFFFF;
    }
}
