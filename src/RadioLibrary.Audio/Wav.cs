using System.Buffers.Binary;
using System.Text;

namespace RadioLibrary.Audio;

/// <summary>The part of WAV that sound needs, and RF64 (EBU Tech 3306) for files beyond 4 GB.</summary>
internal static class Wav
{
    /// <summary>What does not fit 32 bits needs another header.</summary>
    public const long Limit = uint.MaxValue - 1024L;
    public const int HeaderSize = 12 + 8 + 28 + 8 + 16 + 8;

    /// <param name="Tag">1 for whole numbers, 3 for floating point.</param>
    /// <param name="Start">Where the samples begin in the file.</param>
    /// <param name="Length">In bytes, as the file tells it. 0 if it does not.</param>
    public readonly record struct Info(int Tag, int Bits, int Rate, int Channels, long Start, long Length)
    {
        /// <summary>Of all channels together, in bytes.</summary>
        public int Size => Bits / 8 * Channels;
    }

    public static byte[] Header(long frames, int rate, int channels, SoundFormat format, long limit)
    {
        var h = new byte[HeaderSize];
        int bits = format == SoundFormat.Pcm16 ? 16 : 32, size = channels * bits / 8, at = 0;
        long data = frames * size, riff = HeaderSize - 8 + data;
        bool large = riff > limit;
        void Text(string s) { Encoding.ASCII.GetBytes(s).CopyTo(h, at); at += 4; }
        void Int(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(at), v); at += 4; }
        void Short(int v) { BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(at), (ushort)v); at += 2; }
        void Long(long v) { BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(at), v); at += 8; }

        // The large one begins with the same length, so the room is kept.
        Text(large ? "RF64" : "RIFF"); Int(large ? uint.MaxValue : (uint)riff); Text("WAVE");
        Text(large ? "ds64" : "JUNK"); Int(28);
        if (large) { Long(riff); Long(data); Long(frames); Int(0); } else at += 28;
        Text("fmt "); Int(16); Short(format == SoundFormat.Pcm16 ? 1 : 3); Short(channels); Int((uint)rate); Int((uint)(rate * size)); Short(size); Short(bits);
        Text("data"); Int(large ? uint.MaxValue : (uint)data);
        return h;
    }

    /// <exception cref="InvalidDataException">It is no WAV file, or one of a kind that cannot be played.</exception>
    public static Info Read(Stream file)
    {
        var reader = new BinaryReader(file, Encoding.ASCII, true);
        try
        {
            string riff = Four();
            reader.ReadUInt32();
            if (riff is not ("RIFF" or "RF64") || Four() != "WAVE") throw new InvalidDataException("This is no WAV file.");
            Info info = default;
            long large = 0;
            while (true)
            {
                string chunk = Four();
                long length = reader.ReadUInt32(), start = file.Position;
                if (chunk == "ds64") { reader.ReadInt64(); large = reader.ReadInt64(); }
                else if (chunk == "fmt ")
                {
                    int tag = reader.ReadUInt16(), channels = reader.ReadUInt16(), rate = reader.ReadInt32();
                    reader.ReadInt32();
                    int size = reader.ReadUInt16(), bits = reader.ReadUInt16();
                    // The extended form has the real one in its GUID.
                    if (tag == 0xFFFE && length >= 40) { file.Position = start + 24; tag = reader.ReadUInt16(); }
                    if ((tag, bits) is not ((1, 8 or 16 or 24 or 32) or (3, 32 or 64))) throw new InvalidDataException("WAV files of this kind are not supported. Only those without compression are.");
                    if (rate <= 0 || channels is < 1 or > 32 || size != channels * bits / 8) throw new InvalidDataException("The WAV file is damaged.");
                    info = new(tag, bits, rate, channels, 0, 0);
                }
                else if (chunk == "data")
                {
                    if (info.Rate == 0) throw new InvalidDataException("The WAV file is damaged.");
                    // Programs that write to a pipe do not know the length.
                    return info with { Start = start, Length = length == uint.MaxValue ? large : length };
                }
                file.Position = start + length + length % 2;
            }
        }
        catch (EndOfStreamException e) { throw new InvalidDataException("The WAV file is damaged.", e); }

        string Four()
        {
            var four = reader.ReadBytes(4);
            return four.Length == 4 ? Encoding.ASCII.GetString(four) : throw new EndOfStreamException();
        }
    }

    /// <summary>To -1 to 1.</summary>
    public static void ToFloat(ReadOnlySpan<byte> bytes, Info info, Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (info.Tag, info.Bits) switch
            {
                (1, 8) => (bytes[i] - 128) / 128f,
                (1, 16) => BinaryPrimitives.ReadInt16LittleEndian(bytes[(2 * i)..]) / 32768f,
                (1, 24) => ((bytes[3 * i] << 8 | bytes[3 * i + 1] << 16 | bytes[3 * i + 2] << 24) >> 8) / 8388608f,
                (1, _) => BinaryPrimitives.ReadInt32LittleEndian(bytes[(4 * i)..]) / 2147483648f,
                (_, 32) => BinaryPrimitives.ReadSingleLittleEndian(bytes[(4 * i)..]),
                _ => (float)BinaryPrimitives.ReadDoubleLittleEndian(bytes[(8 * i)..]),
            };
        }
    }

    /// <returns>How many values were too large, and were cut off.</returns>
    public static int FromFloat(ReadOnlySpan<float> samples, SoundFormat format, Span<byte> bytes)
    {
        int clipped = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            float v = float.IsNaN(samples[i]) ? 0 : samples[i];
            if (format == SoundFormat.Float32) { BinaryPrimitives.WriteSingleLittleEndian(bytes[(4 * i)..], v); continue; }
            v = MathF.Round(v * 32768);
            // Full scale itself is one step too large, and nobody hears that.
            if (Math.Abs(v) > 32768) clipped++;
            BinaryPrimitives.WriteInt16LittleEndian(bytes[(2 * i)..], (short)Math.Clamp(v, -32768, 32767));
        }
        return clipped;
    }
}
