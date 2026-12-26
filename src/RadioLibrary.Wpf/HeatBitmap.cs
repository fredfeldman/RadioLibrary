using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RadioLibrary;

/// <summary>Adds up how often a beam has crossed each pixel, like the glow of a screen tube.</summary>
internal sealed class HeatBitmap
{
    private WriteableBitmap? _bitmap;
    private float[] _heat = [];
    private int[] _pixels = [];
    private int _width, _height;

    public void Begin(int width, int height)
    {
        if (_width != width || _height != height)
        {
            (_width, _height) = (width, height);
            _bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32, null);
            (_heat, _pixels) = (new float[width * height], new int[width * height]);
        }
        else Array.Clear(_heat);
    }

    /// <summary>A point that may lie between pixels.</summary>
    private void Add(double x, double y, float heat)
    {
        x -= 0.5;
        y -= 0.5;
        // Also false for NaN
        if (!(x > -1 && y > -1 && x < _width && y < _height)) return;
        int left = (int)Math.Floor(x), top = (int)Math.Floor(y);
        float fx = (float)(x - left), fy = (float)(y - top);
        Cell(left, top, heat * (1 - fx) * (1 - fy));
        Cell(left + 1, top, heat * fx * (1 - fy));
        Cell(left, top + 1, heat * (1 - fx) * fy);
        Cell(left + 1, top + 1, heat * fx * fy);
    }

    private void Cell(int x, int y, float heat)
    {
        if (x >= 0 && y >= 0 && x < _width && y < _height) _heat[y * _width + x] += heat;
    }

    /// <summary>A line without its last point, so that the next one can go on from there.</summary>
    public void Line(double x0, double y0, double x1, double y1, float heat)
    {
        // What lies far outside is not worth its steps, and may be infinite.
        y0 = Math.Clamp(y0, -_height, 2.0 * _height);
        y1 = Math.Clamp(y1, -_height, 2.0 * _height);
        double length = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        if (!(length < 1e5)) return;
        int steps = Math.Max(1, (int)Math.Ceiling(length));
        // A short piece gives less, so that many of them are no brighter than one long one.
        float each = heat * (float)Math.Min(1, length / steps);
        for (int n = 0; n < steps; n++) Add(x0 + (x1 - x0) * n / steps, y0 + (y1 - y0) * n / steps, each);
    }

    /// <summary>A round spot with a soft edge.</summary>
    public void Dot(double x, double y, double radius, float heat)
    {
        if (!(x > -radius && y > -radius && x < _width + radius && y < _height + radius)) return;
        for (int row = (int)Math.Floor(y - radius - 1); row <= y + radius; row++)
            for (int column = (int)Math.Floor(x - radius - 1); column <= x + radius; column++)
            {
                double dx = column + 0.5 - x, dy = row + 0.5 - y;
                Cell(column, row, heat * (float)Math.Clamp(radius + 0.5 - Math.Sqrt(dx * dx + dy * dy), 0, 1));
            }
    }

    /// <param name="colors">256, from none to all, premultiplied.</param>
    /// <param name="soft">More heat always shows as brighter. Otherwise 1 is the brightest.</param>
    public BitmapSource End(int[] colors, bool soft)
    {
        for (int n = 0; n < _pixels.Length; n++)
        {
            float heat = _heat[n];
            _pixels[n] = heat <= 0 ? 0 : colors[(int)(255 * (soft ? 1 - MathF.Exp(-heat) : Math.Min(1, heat)))];
        }
        _bitmap!.WritePixels(new Int32Rect(0, 0, _width, _height), _pixels, _width * 4, 0);
        return _bitmap;
    }

    /// <summary>From transparent to a colour.</summary>
    public static int[] Fade(Color c)
    {
        var colors = new int[256];
        for (int n = 0; n < 256; n++)
        {
            int a = c.A * n / 255;
            colors[n] = a << 24 | c.R * a / 255 << 16 | c.G * a / 255 << 8 | c.B * a / 255;
        }
        return colors;
    }

    /// <summary>From transparent through a palette. The weakest level is hardly there at all.</summary>
    public static int[] Fade(RfPalette palette)
    {
        var colors = new int[256];
        for (int n = 0; n < 256; n++)
        {
            var c = palette.ColorAt(n / 255.0);
            int a = Math.Min(255, 4 * n);
            colors[n] = a << 24 | c.R * a / 255 << 16 | c.G * a / 255 << 8 | c.B * a / 255;
        }
        return colors;
    }
}
