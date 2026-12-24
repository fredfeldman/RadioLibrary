using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RadioLibrary;

/// <summary>
/// Draws traces into a bitmap, one value per column of pixels. WPF can stroke a line itself, but for the thousand short
/// steep pieces of a noisy trace that takes a whole processor core at 30 spectra a second.
/// </summary>
internal sealed class TraceBitmap
{
    private WriteableBitmap? _bitmap;
    private int[] _pixels = [], _tops = [];
    private int _width, _height;

    public void Begin(int width, int height)
    {
        if (_width != width || _height != height)
        {
            (_width, _height) = (width, height);
            _bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32, null);
            _pixels = new int[width * height];
            _tops = new int[width];
        }
        else Array.Clear(_pixels);
    }

    public BitmapSource End()
    {
        _bitmap!.WritePixels(new Int32Rect(0, 0, _width, _height), _pixels, _width * 4, 0);
        return _bitmap;
    }

    /// <summary>The area under a trace. Draw it first: it does not blend with what is there.</summary>
    /// <param name="ys">In pixels from the top; NaN where there is no trace.</param>
    /// <param name="colors">One per row.</param>
    public void Fill(ReadOnlySpan<float> ys, ReadOnlySpan<Color> colors)
    {
        int first = _height;
        for (int x = 0; x < _width; x++)
        {
            _tops[x] = float.IsNaN(ys[x]) ? _height : (int)Math.Clamp(MathF.Round(ys[x]), 0, _height);
            first = Math.Min(first, _tops[x]);
        }
        // Row by row, as the memory lies.
        for (int y = first; y < _height; y++)
        {
            int color = Premultiplied(colors[y], 1);
            var row = _pixels.AsSpan(y * _width, _width);
            for (int x = 0; x < row.Length; x++)
                if (y >= _tops[x]) row[x] = color;
        }
    }

    /// <summary>The trace itself. Each column covers the way from halfway its left neighbour to halfway its right one.</summary>
    /// <param name="joined">False leaves a dot in each column.</param>
    public void Stroke(ReadOnlySpan<float> ys, ReadOnlySpan<Color> colors, float thickness, bool joined)
    {
        float half = Math.Max(thickness, 1) / 2;
        for (int x = 0; x < _width; x++)
        {
            float y = ys[x], low = y, high = y;
            if (float.IsNaN(y)) continue;
            if (joined)
            {
                // Comparisons with the NaN of a gap are false, and change nothing.
                float left = x > 0 ? (ys[x - 1] + y) / 2 : y, right = x + 1 < _width ? (ys[x + 1] + y) / 2 : y;
                if (left < low) low = left;
                if (right < low) low = right;
                if (left > high) high = left;
                if (right > high) high = right;
            }
            low -= half;
            high += half;
            int last = Math.Min(_height - 1, (int)MathF.Floor(high));
            for (int row = Math.Max(0, (int)MathF.Floor(low)); row <= last; row++)
            {
                float cover = Math.Min(row + 1, high) - Math.Max(row, low);
                if (cover > 0) Blend(ref _pixels[row * _width + x], Premultiplied(colors[row], cover));
            }
        }
    }

    private static int Premultiplied(Color c, float cover)
    {
        float a = c.A * cover, k = a / 255;
        return (int)(a + 0.5f) << 24 | (int)(c.R * k + 0.5f) << 16 | (int)(c.G * k + 0.5f) << 8 | (int)(c.B * k + 0.5f);
    }

    private static void Blend(ref int below, int above)
    {
        uint a = (uint)above, b = (uint)below, rest = 255 - (a >> 24);
        if (rest == 0 || b == 0) { below = above; return; }
        // Two channels at a time. Rounded down, so that a sum never spills into the next channel.
        uint odd = ((b >> 8 & 0xFF00FF) * rest + 0x800080) >> 8 & 0xFF00FF, even = ((b & 0xFF00FF) * rest + 0x800080) >> 8 & 0xFF00FF;
        below = (int)(a + (odd << 8 | even));
    }
}
