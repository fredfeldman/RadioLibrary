namespace RadioLibrary.Radio;

// A CI-V command or reply: FE FE <to> <from> <command> <data> FD
internal static class CivFrame
{
    public const byte Preamble = 0xFE;
    public const byte Terminator = 0xFD;
    public const byte Ok = 0xFB;
    public const byte Rejected = 0xFA;

    // the default address of the IC-9700
    public const byte Radio = 0xA2;
    public const byte Controller = 0xE0;

    // the smallest frame, a command without data
    public const int MinSize = 6;

    public static byte[] Build(params byte[] commandAndData) => BuildFor(Radio, Controller, commandAndData);

    // not an overload of Build: the compiler would take the command for the address
    public static byte[] BuildFor(byte to, byte from, params byte[] commandAndData)
    {
        return [Preamble, Preamble, to, from, .. commandAndData, Terminator];
    }

    public static byte[] GetData(byte[] frame) => frame[5..^1];

    // two digits in a byte, the lowest digits are in the first byte
    public static byte[] ToBcd(long value, int size)
    {
        var result = new byte[size];

        for (int i = 0; i < size; i++)
        {
            result[i] = (byte)(value % 10 | value / 10 % 10 << 4);
            value /= 100;
        }

        return result;
    }

    public static long FromBcd(ReadOnlySpan<byte> data)
    {
        long result = 0;
        for (int i = data.Length - 1; i >= 0; i--) result = result * 100 + (data[i] >> 4) * 10 + (data[i] & 0xF);
        return result;
    }

    // Takes the first complete frame out of the received bytes, null if there is none yet
    public static byte[]? Extract(List<byte> buffer)
    {
        while (true)
        {
            int start = 0;
            while (start + 1 < buffer.Count && !(buffer[start] == Preamble && buffer[start + 1] == Preamble)) start++;

            // the last byte may be the first half of the preamble
            if (start + 1 >= buffer.Count)
            {
                if (buffer.Count > 0) buffer.RemoveRange(0, buffer[^1] == Preamble ? buffer.Count - 1 : buffer.Count);
                return null;
            }

            while (start + 2 < buffer.Count && buffer[start + 2] == Preamble) start++;
            buffer.RemoveRange(0, start);

            int end = buffer.IndexOf(Terminator);
            if (end < 0) return null;

            var frame = buffer.GetRange(0, end + 1).ToArray();
            buffer.RemoveRange(0, end + 1);
            if (frame.Length >= MinSize) return frame;
        }
    }
}
