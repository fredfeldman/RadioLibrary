using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>
/// The colours of levels, weakest first. In XAML write a name (<c>Palette="Turbo"</c>) or your own colours
/// (<c>Palette="Black, #0040FF, Yellow, White"</c>).
/// </summary>
[TypeConverter(typeof(RfPaletteConverter))]
public sealed class RfPalette
{
    private readonly Color[] _colors;

    private RfPalette(string name, params Color[] colors) => (Name, _colors) = (name, colors);

    public string Name { get; }

    /// <summary>Black, blue, cyan, yellow, red: the usual one of SDR programs.</summary>
    public static RfPalette Classic { get; } = Hex("Classic", 0x000010, 0x000050, 0x0030B0, 0x0090E0, 0x20E0C0, 0xF0F040, 0xFF9000, 0xFF2000, 0xFFFFFF);
    public static RfPalette Turbo { get; } = Hex("Turbo", 0x30123B, 0x4145AB, 0x4675ED, 0x39A2FC, 0x1BCFD4, 0x24ECA6, 0x61FC6C, 0xA4FC3B, 0xD1E834, 0xF3C63A, 0xFE9B2D, 0xF36315, 0xD93806, 0xB11901, 0x7A0402);
    /// <summary>Even steps of brightness, and safe for colour-blind users.</summary>
    public static RfPalette Viridis { get; } = Hex("Viridis", 0x440154, 0x482878, 0x3E4989, 0x31688E, 0x26828E, 0x1F9E89, 0x35B779, 0x6DCD59, 0xB4DE2C, 0xFDE725);
    /// <summary>Even steps of brightness from black, and safe for colour-blind users.</summary>
    public static RfPalette Inferno { get; } = Hex("Inferno", 0x000004, 0x1B0C41, 0x4A0C6B, 0x781C6D, 0xA52C60, 0xCF4446, 0xED6925, 0xFB9B06, 0xF7D13D, 0xFCFFA4);
    public static RfPalette Grayscale { get; } = Hex("Grayscale", 0x000000, 0xFFFFFF);
    public static RfPalette Green { get; } = Hex("Green", 0x000400, 0x004010, 0x00A030, 0x40FF60, 0xE0FFE0);
    public static RfPalette Ice { get; } = Hex("Ice", 0x000008, 0x001848, 0x0058A8, 0x40B0F0, 0xFFFFFF);

    /// <summary>The built-in palettes, for a list to choose from.</summary>
    public static IReadOnlyList<RfPalette> All { get; } = [Classic, Turbo, Viridis, Inferno, Grayscale, Green, Ice];

    /// <summary>Your own: at least two colours, evenly spaced from the weakest to the strongest level.</summary>
    public static RfPalette FromColors(string name, params Color[] colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Length < 2) throw new ArgumentException("A palette needs at least two colours.", nameof(colors));
        return new(name, [.. colors]);
    }

    /// <param name="position">0 is the weakest level, 1 the strongest.</param>
    public Color ColorAt(double position)
    {
        double p = Math.Clamp(position, 0, 1) * (_colors.Length - 1);
        int i = Math.Min((int)p, _colors.Length - 2);
        double f = p - i;
        Color a = _colors[i], b = _colors[i + 1];
        byte Mix(byte x, byte y) => (byte)Math.Round(x + (y - x) * f);
        return Color.FromRgb(Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B));
    }

    /// <summary>256 colours as BGRA pixels.</summary>
    internal int[] ToPixels(double gamma, bool inverted)
    {
        var pixels = new int[256];
        for (int i = 0; i < 256; i++)
        {
            double t = Math.Pow(i / 255.0, gamma);
            pixels[i] = ToPixel(ColorAt(inverted ? 1 - t : t));
        }
        return pixels;
    }

    internal static int ToPixel(Color c) => unchecked((int)0xFF000000) | c.R << 16 | c.G << 8 | c.B;

    public override string ToString() => Name;

    private static RfPalette Hex(string name, params int[] rgb) =>
        new(name, [.. rgb.Select(c => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c))]);
}

public sealed class RfPaletteConverter : TypeConverter
{
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
        sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        if (value is not string text) return base.ConvertFrom(context, culture, value);
        text = text.Trim();
        if (RfPalette.All.FirstOrDefault(p => p.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } named) return named;
        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            throw new FormatException($"'{text}' is no palette. Use {string.Join(", ", RfPalette.All)}, or two or more colours with commas between them.");
        return RfPalette.FromColors(text, [.. parts.Select(p => (Color)ColorConverter.ConvertFromString(p))]);
    }
}
