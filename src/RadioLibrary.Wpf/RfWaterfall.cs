using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RadioLibrary;

/// <summary>
/// Spectra as lines of colour, one after the other. Feed it with <see cref="RfDisplay.Push(ReadOnlySpan{float})"/> or
/// <see cref="RfDisplay.Feed"/>.
/// </summary>
/// <remarks>
/// It keeps the levels of each line, and the frequencies they belong to. So zooming, retuning or another palette redraws
/// the past too, with each line in its right place. A new line alone costs one row of pixels: the picture is a ring that
/// the bitmap holds twice, and drawing it shifted scrolls it.
/// </remarks>
public partial class RfWaterfall : RfHistoryDisplay
{
    public static readonly DependencyProperty DirectionProperty = Register<RfWaterfall, WaterfallDirection>(nameof(Direction), WaterfallDirection.NewestAtTop, Redraw.Data);
    [Category("Waterfall")] public WaterfallDirection Direction { get => Get<WaterfallDirection>(DirectionProperty); set => SetValue(DirectionProperty, value); }

    public static readonly DependencyProperty LineHeightProperty = Register<RfWaterfall, int>(nameof(LineHeight), 1, Redraw.Data, valid: v => v is >= 1 and <= 64);
    /// <summary>In pixels of the screen.</summary>
    [Category("Waterfall")] public int LineHeight { get => Get<int>(LineHeightProperty); set => SetValue(LineHeightProperty, value); }

    public static readonly DependencyProperty GammaProperty = Register<RfWaterfall, double>(nameof(Gamma), 1, Redraw.Data, valid: v => v is >= 0.1 and <= 10);
    /// <summary>Above 1 darkens weak signals, below 1 lifts them.</summary>
    [Category("Look")] public double Gamma { get => Get<double>(GammaProperty); set => SetValue(GammaProperty, value); }

    public static readonly DependencyProperty InvertPaletteProperty = Register<RfWaterfall, bool>(nameof(InvertPalette), false, Redraw.Data);
    [Category("Look")] public bool InvertPalette { get => Get<bool>(InvertPaletteProperty); set => SetValue(InvertPaletteProperty, value); }

    public static readonly DependencyProperty EmptyColorProperty = Register<RfWaterfall, Color>(nameof(EmptyColor), Color.FromRgb(8, 10, 18), Redraw.Data);
    /// <summary>Where nothing was received.</summary>
    [Category("Look")] public Color EmptyColor { get => Get<Color>(EmptyColorProperty); set => SetValue(EmptyColorProperty, value); }

    public static readonly DependencyProperty TimeAxisProperty = Register<RfWaterfall, TimeAxisMode>(nameof(TimeAxis), TimeAxisMode.LocalTime);
    [Category("Axes")] public TimeAxisMode TimeAxis { get => Get<TimeAxisMode>(TimeAxisProperty); set => SetValue(TimeAxisProperty, value); }

    static RfWaterfall()
    {
        // Lines and tints over the picture change what its colours say: off until asked for.
        ShowMarksProperty.OverrideMetadata(typeof(RfWaterfall), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
        ShowGridProperty.OverrideMetadata(typeof(RfWaterfall), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
        GridBrushProperty.OverrideMetadata(typeof(RfWaterfall), new FrameworkPropertyMetadata(Solid(70, 255, 255, 255), FrameworkPropertyMetadataOptions.AffectsRender));
    }

    // The picture: _rows lines, held twice, from row _top.
    private WriteableBitmap? _bitmap;
    private int _rows, _top;
    private bool _stale = true;
    private int[] _colors = [];
    private Workspace _work = new(0);

    protected override void OnViewChanged()
    {
        if (!HoldPicture) _stale = true;
    }

    private int RowsFor(Rect plot) => plot.IsEmpty ? 1 : Math.Max(1, (int)Math.Ceiling(plot.Height / RowHeight - 1e-6));

    /// <summary>In pixels of the screen, below 1 when lines share a row.</summary>
    private double LinePixels => LineHeight * TimeZoom;

    private protected override int RowsInView => RowsFor(PlotArea);
    private protected override int LinesPerRow => Math.Max(1, (int)Math.Round(1 / LinePixels));
    private protected override double ZoomFor(int lines) => PlotArea.IsEmpty ? 1 : Math.Floor(PlotArea.Height * PixelScale / lines) is >= 1 and var pixels
        ? pixels / LineHeight : 1 / Math.Ceiling(lines / (PlotArea.Height * PixelScale)) / LineHeight;

    private protected override void OnLineShown()
    {
        if (IsBackgroundOld) _stale = true;
        if (_stale || _bitmap is null) return;
        bool atTop = Direction == WaterfallDirection.NewestAtTop;
        // While its row is not full, a line only changes that row.
        bool isNew = ViewSerial % LinesPerRow == 0;
        if (atTop && isNew) _top = (_top - 1 + _rows) % _rows;
        if (!atTop && isNew) _top = (_top + 1) % _rows;
        int row = atTop ? _top : (_top - 1 + _rows) % _rows;
        Paint(AgesOf(0), CurrentLook(), _work);
        _bitmap.Lock();
        CopyRow(_work.Pixels, row, _bitmap.BackBuffer, _bitmap.BackBufferStride);
        _bitmap.AddDirtyRect(new(0, row, _bitmap.PixelWidth, 1));
        _bitmap.AddDirtyRect(new(0, row + _rows, _bitmap.PixelWidth, 1));
        _bitmap.Unlock();
    }

    // ── Drawing ──

    private protected override bool GridOverData => true;

    /// <summary>The options that colour a row.</summary>
    private readonly record struct Look(Projection By, double Bottom, double Range, int Empty, int[] Colors);

    private sealed class Workspace(int width) : Room
    {
        public readonly int[] Pixels = new int[width];
        public readonly float[] Columns = new float[width];
    }

    private Look CurrentLook() => new(CurrentProjection(_work.Pixels.Length), ReferenceLevel - LevelRange, LevelRange, RfPalette.ToPixel(EmptyColor), _colors);

    /// <summary>Colours one row into the pixels of <paramref name="work"/>.</summary>
    private void Paint((int, int) ages, in Look look, Workspace work)
    {
        var pixels = work.Pixels;
        if (!ProjectRow(ages, look.By, work.Columns, work)) { Array.Fill(pixels, look.Empty); return; }
        float bottom = (float)look.Bottom, scale = (float)(255 / look.Range);
        for (int x = 0; x < pixels.Length; x++)
        {
            float v = work.Columns[x];
            pixels[x] = float.IsNegativeInfinity(v) ? look.Empty : look.Colors[(int)Math.Clamp((v - bottom) * scale + 0.5f, 0, 255)];
        }
    }

    /// <summary>Copies a line to a row of the ring, in both its copies.</summary>
    private void CopyRow(int[] pixels, int row, nint buffer, int stride)
    {
        for (int y = row; y < 2 * _rows; y += _rows) Marshal.Copy(pixels, 0, buffer + (nint)y * stride, pixels.Length);
    }

    private void PaintAll(int width, int rows)
    {
        if (_bitmap is null || _bitmap.PixelWidth != width || _rows != rows)
        {
            _bitmap = new(width, 2 * rows, 96, 96, PixelFormats.Bgr32, null);
            _work = new(width);
            _rows = rows;
        }
        _colors = Palette.ToPixels(Gamma, InvertPalette);
        _top = 0;
        // Only once, as other threads may not read it.
        int per = LinesPerRow;
        long view = ViewSerial;
        bool atTop = Direction == WaterfallDirection.NewestAtTop;
        var look = CurrentLook();
        _bitmap.Lock();
        nint buffer = _bitmap.BackBuffer;
        int stride = _bitmap.BackBufferStride;
        // Half the processor at most: the radio needs some too.
        var some = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) };
        Parallel.For(0, rows, some, () => new Workspace(width), (row, _, work) =>
        {
            long first = (view / per - (atTop ? row : rows - 1 - row)) * per;
            Paint(((int)(Serial - Math.Min(first + per - 1, view)), (int)(Serial - first)), look, work);
            CopyRow(work.Pixels, row, buffer, stride);
            return work;
        }, _ => { });
        _bitmap.AddDirtyRect(new(0, 0, width, 2 * rows));
        _bitmap.Unlock();
        _stale = false;
    }

    /// <summary>The height of a row in units of WPF.</summary>
    private double RowHeight => Math.Max(1, Math.Round(LinePixels)) / PixelScale;

    protected override void DrawData(DrawingContext dc, Rect plot)
    {
        int width = Math.Max(1, (int)Math.Round(plot.Width * PixelScale));
        int rows = RowsFor(plot);
        if (_stale || _bitmap is null || _bitmap.PixelWidth != width || _rows != rows) PaintAll(width, rows);
        double top = Direction == WaterfallDirection.NewestAtTop ? plot.Top : plot.Bottom - rows * RowHeight;
        dc.DrawImage(_bitmap, new(plot.Left, top - _top * RowHeight, plot.Width, 2 * rows * RowHeight));
    }

    /// <summary>The age in lines, counted from the newest, at a vertical position.</summary>
    private int AgeAt(double y, Rect plot) =>
        AgesOf(RowAt(y, plot)).Newest;

    private int RowAt(double y, Rect plot) =>
        Math.Max(0, (int)Math.Floor((Direction == WaterfallDirection.NewestAtTop ? y - plot.Top : plot.Bottom - y) / RowHeight));

    /// <summary>When the line at a vertical position in the control was received, in UTC. Null where there is none.</summary>
    public DateTime? TimeAt(double y)
    {
        var plot = PlotArea;
        return plot.IsEmpty || y < plot.Top || y > plot.Bottom ? null : LineAt(AgeAt(y, plot))?.Time;
    }

    private string TimeText(DateTime utc, double step)
    {
        if (TimeAxis == TimeAxisMode.Elapsed)
        {
            double age = (LineAt(0)!.Time - utc).TotalSeconds;
            return age < 60 ? "-" + age.ToString(step < 1 ? "0.0##" : "0", CultureInfo.InvariantCulture) + " s"
                : TimeSpan.FromSeconds(Math.Round(age)).ToString(age < 3600 ? @"\-m\:ss" : @"\-d\.hh\:mm\:ss", CultureInfo.InvariantCulture).Replace("-0.", "-");
        }
        var time = TimeAxis == TimeAxisMode.LocalTime ? utc.ToLocalTime() : utc;
        return time.ToString(step < 1 ? "HH:mm:ss.f" : "HH:mm:ss", CultureInfo.InvariantCulture);
    }

    protected override void DrawLeftAxis(DrawingContext dc, Rect plot)
    {
        if (TimeAxis == TimeAxisMode.None || LineCount < 2) return;
        int from = ScrollOffset, to = (int)Math.Min(LineCount, (long)from + LinesInView);
        if (to - from < 2) return;
        double seconds = Math.Abs((LineAt(from)!.Time - LineAt(to - 1)!.Time).TotalSeconds);
        double height = (RowOf(to - 1) + 1) * RowHeight, textHeight = FontSize * 1.33;
        double step = SpectrumMath.NiceTimeStep(seconds / Math.Max(1, height / Math.Max(44, 2.5 * textHeight)));
        var pen = ShowGrid ? PenOf(GridBrush) : null;

        // Clock labels sit on round times and scroll with the lines. Ages count from the newest line, which stands still.
        var newest = LineAt(0)!.Time;
        double Position(DateTime t) => TimeAxis == TimeAxisMode.Elapsed ? (newest - t).TotalSeconds
            : (TimeAxis == TimeAxisMode.LocalTime ? t.ToLocalTime() : t).TimeOfDay.TotalSeconds;
        double last = double.NegativeInfinity, before = Math.Floor(Position(LineAt(from)!.Time) / step + 1e-6);
        for (int age = from + 1; age < to; age++)
        {
            var time = LineAt(age)!.Time;
            double now = Math.Floor(Position(time) / step + 1e-6);
            if (now == before) continue;
            // Going back over a round time: the line before this one was the first after it.
            int at = TimeAxis == TimeAxisMode.Elapsed ? age : age - 1;
            before = now;
            double along = (RowOf(at) + 0.5) * RowHeight;
            if (along - last < textHeight + 4) continue;
            last = along;
            double y = Direction == WaterfallDirection.NewestAtTop ? plot.Top + along : plot.Bottom - along;
            if (y < plot.Top || y > plot.Bottom) continue;
            if (pen is not null) HorizontalLine(dc, pen, y, plot);
            if (AxisWidth < 1) continue;
            var text = Text(TimeText(LineAt(at)!.Time, step));
            dc.DrawText(text, new(plot.Left - 6 - text.Width, Math.Clamp(y - text.Height / 2, plot.Top, Math.Max(plot.Top, plot.Bottom - text.Height))));
        }
    }

    protected override string CursorDetail(Point mouse, Rect plot)
    {
        if (LineOf(RowAt(mouse.Y, plot), FrequencyAt(mouse.X)) is not { } line) return "";
        string level = LevelText(line, FrequencyAt(mouse.X));
        string time = TimeAxis == TimeAxisMode.None ? "" : TimeText(line.Time, 0.1);
        return string.Join("\n", new[] { level, time }.Where(s => s.Length > 0));
    }

    // ── Input ──

    private double _dragY;
    private int _dragOffset;

    private protected override Cursor? OwnCursor(Point p, Rect plot) => OverLeftAxis(p, plot) ? Cursors.SizeNS : null;

    private protected override bool BeginOwnDrag(Point p, Rect plot)
    {
        (_dragY, _dragOffset) = (p.Y, ScrollOffset);
        return OverLeftAxis(p, plot) || BeginBox(p, plot);
    }

    private protected override void ContinueOwnDrag(Point p, Rect plot)
    {
        if (ContinueBox(p, plot)) return;
        double moved = Direction == WaterfallDirection.NewestAtTop ? _dragY - p.Y : p.Y - _dragY;
        ScrollTo(_dragOffset + (int)(moved / RowHeight) * LinesPerRow);
    }

    private protected override void WheelAxis(double notches, Point p, bool control)
    {
        if (control) ZoomTime(Math.Pow(1.25, notches), (double)RowAt(p.Y, PlotArea) / RowsInView);
        else ScrollTo(ScrollOffset - (int)Math.Round(notches * 40) * LinesPerRow * (Direction == WaterfallDirection.NewestAtTop ? 1 : -1));
    }
}
