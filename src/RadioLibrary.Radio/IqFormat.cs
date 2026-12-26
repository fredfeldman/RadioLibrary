using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace RadioLibrary.Radio;

/// <summary>How I and Q are written as bytes, in turn.</summary>
public enum IqFormat
{
    /// <summary>8 bits without a sign, as RTL-SDR gives.</summary>
    Cu8,
    /// <summary>8 bits, as HackRF gives.</summary>
    Cs8,
    /// <summary>16 bits. Enough for nearly every radio.</summary>
    Cs16,
    /// <summary>32-bit floating point.</summary>
    Cf32,
}

internal static class IqConvert
{
    /// <summary>The size of I and Q together.</summary>
    public static int BytesPerSample(IqFormat format) => format switch { IqFormat.Cu8 or IqFormat.Cs8 => 2, IqFormat.Cs16 => 4, _ => 8 };

    /// <summary>To -1 to 1.</summary>
    public static void ToFloat(ReadOnlySpan<byte> bytes, IqFormat format, Span<float> iq)
    {
        switch (format)
        {
            case IqFormat.Cu8:
                for (int i = 0; i < iq.Length; i++) iq[i] = (bytes[i] - 127.5f) / 128;
                break;
            case IqFormat.Cs8:
                for (int i = 0; i < iq.Length; i++) iq[i] = (sbyte)bytes[i] / 128f;
                break;
            case IqFormat.Cs16:
                for (int i = 0; i < iq.Length; i++) iq[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes[(2 * i)..]) / 32768f;
                break;
            default:
                if (BitConverter.IsLittleEndian) MemoryMarshal.Cast<byte, float>(bytes)[..iq.Length].CopyTo(iq);
                else for (int i = 0; i < iq.Length; i++) iq[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes[(4 * i)..]);
                break;
        }
    }

    /// <returns>How many values were too large, and were cut off.</returns>
    public static int FromFloat(ReadOnlySpan<float> iq, IqFormat format, Span<byte> bytes)
    {
        int clipped = 0;
        switch (format)
        {
            case IqFormat.Cu8:
                for (int i = 0; i < iq.Length; i++) bytes[i] = (byte)Whole(iq[i] * 128 + 127.5f, 0, 255);
                break;
            case IqFormat.Cs8:
                for (int i = 0; i < iq.Length; i++) bytes[i] = (byte)(sbyte)Whole(iq[i] * 128, -128, 127);
                break;
            case IqFormat.Cs16:
                for (int i = 0; i < iq.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes[(2 * i)..], (short)Whole(iq[i] * 32768, -32768, 32767));
                break;
            default:
                for (int i = 0; i < iq.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes[(4 * i)..], iq[i]);
                break;
        }
        return clipped;

        float Whole(float v, float low, float high)
        {
            if (float.IsNaN(v)) return 0;
            v = MathF.Round(v);
            // Full scale itself is one step too large, and nobody hears that.
            if (v < low - 1 || v > high + 1) clipped++;
            return Math.Clamp(v, low, high);
        }
    }
}
