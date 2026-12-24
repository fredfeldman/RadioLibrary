using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RadioLibrary;

/// <summary>Fills the columns of a line with levels in dB; -infinity where there is nothing.</summary>
/// <param name="age">0 is the newest, at the front.</param>
internal delegate void LandscapeLine(int age, Span<float> columns);

/// <summary>From where a landscape is seen.</summary>
/// <param name="Tilt">The part of the height that the floor takes.</param>
/// <param name="Skew">Where the past goes: -1 to the left edge, 1 to the right edge.</param>
/// <param name="Back">The width of the far edge against the near one.</param>
/// <param name="Lines">From front to back.</param>
internal readonly record struct Camera(double Tilt, double Skew, double Back, int Lines)
{
    /// <summary>A line on the floor.</summary>
    /// <param name="Left">As a part of the width of the plot.</param>
    /// <param name="Width">Likewise. Heights shrink as much.</param>
    /// <param name="Rise">Above the front edge, as a part of the height of the floor.</param>
    public readonly record struct Place(double Left, double Width, double Rise);

    public Place At(double age)
    {
        double t = age / (Lines - 1);
        if (Back > 0.999) return new(Skew * 0.5 * t, 1, t);
        // Things shrink by one over their distance, and the floor rises as they shrink.
        double width = 1 / (1 + (1 / Back - 1) * t), rise = (1 - width) / (1 - Back);
        return new((1 - width) * (0.5 + Skew * 0.5), width, rise);
    }

    /// <summary>The age at a height above the front edge.</summary>
    public double AgeAt(double rise)
    {
        rise = Math.Clamp(rise, 0, 1);
        if (Back > 0.999) return rise * (Lines - 1);
        double width = 1 - rise * (1 - Back);
        return (1 / width - 1) / (1 / Back - 1) * (Lines - 1);
    }

    public double FloorHeight(Rect plot) => plot.Height * Tilt;

    /// <summary>What the whole level range takes at the front.</summary>
    public double RidgeHeight(Rect plot) => plot.Height * (1 - Tilt) / Math.Max(Back, 0.5);

    /// <summary>A place on the floor.</summary>
    /// <param name="part">Of the way from the left edge to the right one.</param>
    public Point Floor(double part, double age, Rect plot)
    {
        var place = At(age);
        return new(plot.Left + (place.Left + part * place.Width) * plot.Width, plot.Bottom - place.Rise * FloorHeight(plot));
    }

    /// <summary>A range between two parts of the width, from front to back.</summary>
    public Geometry Strip(double from, double to, Rect plot)
    {
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(Floor(from, 0, plot), true, true);
            g.LineTo(Floor(from, Lines - 1, plot), false, false);
            g.LineTo(Floor(to, Lines - 1, plot), false, false);
            g.LineTo(Floor(to, 0, plot), false, false);
        }
        shape.Freeze();
        return shape;
    }

    public void DrawGrid(DrawingContext dc, Pen? pen, Rect plot)
    {
        foreach (double rise in new[] { 0, 0.25, 0.5, 0.75, 1 })
        {
            double age = AgeAt(rise);
            dc.DrawLine(pen, Floor(0, age, plot), Floor(1, age, plot));
        }
    }
}

/// <param name="Colors">256, weakest first.</param>
/// <param name="Bottom">In dB, the level of the floor.</param>
/// <param name="Range">In dB, up to the full height.</param>
internal readonly record struct LandscapeLook(SurfaceStyle Style, int[] Colors, Color FadeColor, double Fade, double Thickness, double Bottom, double Range);

/// <summary>
/// Draws lines of levels as a landscape, by hand and from front to back. Each column of pixels remembers how high it is
/// filled, so what a nearer line hides is never drawn. Each pixel remembers its line, so that the mouse can find it.
/// </summary>
internal sealed class Landscape
{
    private WriteableBitmap? _bitmap;
    private int[] _pixels = [], _horizon = [];
    private short[] _shown = [];            // the age of the line in each pixel, or -1
    private float[] _columns = [], _near = [], _far = [];
    private int _width, _height;

    public void Draw(DrawingContext dc, Rect plot, double scale, in Camera camera, in LandscapeLook look, int count, LandscapeLine line)
    {
        int width = Math.Max(1, (int)Math.Round(plot.Width * scale)), height = Math.Max(1, (int)Math.Round(plot.Height * scale));
        if (width != _width || height != _height)
        {
            (_width, _height) = (width, height);
            _bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32, null);
            (_pixels, _shown) = (new int[width * height], new short[width * height]);
            (_horizon, _columns, _near, _far) = (new int[width], new float[width], new float[width], new float[width]);
        }
        else Array.Clear(_pixels);
        Array.Fill(_shown, (short)-1);
        Array.Fill(_horizon, height);
        Array.Fill(_near, float.NaN);
        double floor = camera.FloorHeight(plot) * scale, ridge = camera.RidgeHeight(plot) * scale;
        for (int age = 0; age < count; age++) Paint(age, camera.At(age), look, line, floor, ridge, Math.Max(1, (int)Math.Round(look.Thickness * scale)));
        _bitmap!.WritePixels(new(0, 0, width, height), _pixels, width * 4, 0);
        dc.DrawImage(_bitmap, plot);
    }

    private void Paint(int age, Camera.Place place, in LandscapeLook look, LandscapeLine line, double floor, double ridge, int thickness)
    {
        int left = (int)Math.Round(place.Left * _width), count = Math.Clamp((int)Math.Round(place.Width * _width), 1, _width);
        var columns = _columns.AsSpan(0, count);
        line(age, columns);
        float foot = (float)(_height - place.Rise * floor), high = (float)(ridge * place.Width);
        float bottom = (float)look.Bottom, perDb = (float)(1 / look.Range);
        int body = RfPalette.ToPixel(look.FadeColor), dim = (int)(256 * (1 - look.Fade * place.Rise));
        bool cards = look.Style == SurfaceStyle.Bars;
        Array.Fill(_far, float.NaN);

        for (int c = 0; c < count; c++)
        {
            int x = left + c;
            float level = columns[c];
            if (x < 0 || x >= _width || float.IsNegativeInfinity(level)) continue;
            float part = Math.Clamp((level - bottom) * perDb, 0, 1);
            _far[x] = part;
            int top = Math.Max(0, (int)MathF.Round(foot - part * high)), hidden = _horizon[x];
            if (top >= hidden) continue;
            _horizon[x] = top;

            if (look.Style == SurfaceStyle.Lines)
            {
                int color = Mix(look.Colors[(int)(part * 255)], body, dim);
                for (int y = top; y < hidden; y++) Put(x, y, y < top + thickness ? color : body, age);
                continue;
            }
            if (cards)
            {
                // Each bar stands on the floor by itself, lit along its top edge.
                int feet = Math.Min(hidden, (int)MathF.Round(foot));
                for (int y = top; y < feet; y++)
                {
                    float at = Math.Clamp((foot - y) / high, 0, part);
                    Put(x, y, Mix(look.Colors[(int)(at * 255)], body, y < top + thickness ? dim : dim * 3 / 4), age);
                }
                continue;
            }
            float near = _near[x];
            for (int y = top; y < hidden; y++)
            {
                // The front is cut open: there, the colours are those of the levels at the height. Behind it, the
                // surface runs from the line before to this one.
                float at = age == 0 ? Math.Clamp((foot - y) / high, 0, part) : float.IsNaN(near) ? part : part + (near - part) * (y - top) / (hidden - top);
                int light = age == 0 ? 170 : dim;
                if (look.Style == SurfaceStyle.SurfaceAndLines && y < top + thickness) light = light * 5 / 9;
                Put(x, y, Mix(look.Colors[(int)(at * 255)], body, light), age);
            }
        }
        (_near, _far) = (_far, _near);
    }

    private void Put(int x, int y, int color, int age)
    {
        int i = y * _width + x;
        _pixels[i] = color;
        _shown[i] = (short)age;
    }

    /// <param name="part">Of 256, how much of <paramref name="color"/>.</param>
    private static int Mix(int color, int other, int part)
    {
        int rest = 256 - part;
        int rb = ((color & 0xFF00FF) * part + (other & 0xFF00FF) * rest) >>> 8 & 0xFF00FF;
        int g = ((color & 0xFF00) * part + (other & 0xFF00) * rest) >>> 8 & 0xFF00;
        return unchecked((int)0xFF000000) | rb | g;
    }

    /// <summary>The line at a place, and how far through it from left to right. Beside the lines, the floor counts.</summary>
    public (int Age, double Part) Pick(Point p, Rect plot, double scale, in Camera camera)
    {
        int x = (int)((p.X - plot.Left) * scale), y = (int)((p.Y - plot.Top) * scale), age = -1;
        if (x >= 0 && y >= 0 && x < _width && y < _height) age = _shown[y * _width + x];
        if (age < 0) age = (int)Math.Round(camera.AgeAt((plot.Bottom - p.Y) / camera.FloorHeight(plot)));
        var place = camera.At(age);
        return (age, Math.Clamp(((p.X - plot.Left) / plot.Width - place.Left) / place.Width, 0, 1));
    }
}
