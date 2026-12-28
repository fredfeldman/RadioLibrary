using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioLibrary;

public partial class RfWaterfall
{
    public static readonly DependencyProperty MeasureOnDragProperty = Register<RfWaterfall, bool>(nameof(MeasureOnDrag), false, Redraw.No, changed: d => d.TellHistory());
    /// <summary>Dragging with the left button draws a box, and tells what is in it. Without this, Shift and dragging does.</summary>
    [Category("Analysis")] public bool MeasureOnDrag { get => Get<bool>(MeasureOnDragProperty); set => SetValue(MeasureOnDragProperty, value); }

    public static readonly DependencyProperty ShowTimeTraceProperty = Register<RfWaterfall, bool>(nameof(ShowTimeTrace), false, changed: d => d.TellHistory());
    /// <summary>Draws the level over time at the right: at the frequency under the mouse, else in the passband. It shows how a signal is keyed.</summary>
    [Category("Analysis")] public bool ShowTimeTrace { get => Get<bool>(ShowTimeTraceProperty); set => SetValue(ShowTimeTraceProperty, value); }

    public static readonly DependencyProperty ShowSpectrumTraceProperty = Register<RfWaterfall, bool>(nameof(ShowSpectrumTrace), false, changed: d => d.TellHistory());
    /// <summary>Draws the spectrum of the line under the mouse at the lower edge, else that of the newest line in view.</summary>
    [Category("Analysis")] public bool ShowSpectrumTrace { get => Get<bool>(ShowSpectrumTraceProperty); set => SetValue(ShowSpectrumTraceProperty, value); }

    public static readonly DependencyProperty TraceBrushProperty = Register<RfWaterfall, Brush?>(nameof(TraceBrush), Solid(255, 120, 235, 160));
    [Category("Look")] public Brush? TraceBrush { get => Get<Brush?>(TraceBrushProperty); set => SetValue(TraceBrushProperty, value); }

    private static readonly DependencyPropertyKey MeasurementKey = DependencyProperty.RegisterReadOnly(nameof(Measurement), typeof(WaterfallMeasurement), typeof(RfWaterfall),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((RfWaterfall)d).MeasurementChanged?.Invoke(d, EventArgs.Empty)));
    public static readonly DependencyProperty MeasurementProperty = MeasurementKey.DependencyProperty;
    /// <summary>What was found in the box, or null without one.</summary>
    [Browsable(false)] public WaterfallMeasurement? Measurement => Get<WaterfallMeasurement?>(MeasurementProperty);

    /// <summary>A box was drawn, or taken away.</summary>
    public event EventHandler? MeasurementChanged;

    // The box, by the numbers of its lines, so that it moves with them.
    private (double Start, double Stop, long Oldest, long Newest)? _box;
    private Point _boxFrom;
    private double _boxHz;
    private long _boxSerial;
    private bool _drawingBox;

    /// <summary>Draws a box, and tells what is in it. Null if there are no lines.</summary>
    /// <param name="begin">The oldest line, by its time.</param>
    public WaterfallMeasurement? Measure(double startHz, double stopHz, DateTime begin, DateTime end)
    {
        if (!(stopHz > startHz) || end < begin) throw new ArgumentException("The box must end after its beginning.");
        (begin, end) = (begin.ToUniversalTime(), end.ToUniversalTime());
        int newest = -1, oldest = -1;
        for (int age = 0; age < LineCount; age++)
        {
            var time = LineAt(age)!.Time;
            if (time < begin || time > end) continue;
            if (newest < 0) newest = age;
            oldest = age;
        }
        if (newest < 0)
        {
            ClearMeasurement();
            return null;
        }
        _box = (startHz, stopHz, Serial - oldest, Serial - newest);
        Evaluate();
        return Measurement;
    }

    public void ClearMeasurement()
    {
        _box = null;
        SetValue(MeasurementKey, null);
        InvalidateVisual();
    }

    /// <summary>Shows the box as large as it goes, in frequency and in time.</summary>
    public void ZoomToMeasurement()
    {
        if (_box is not { } box || LineAt((int)Math.Min(int.MaxValue, Serial - box.Oldest)) is not { } from || LineAt((int)(Serial - box.Newest)) is not { } to) return;
        ShowRange(box.Start, box.Stop);
        ShowTimeRange(from.Time, to.Time);
    }

    private void Evaluate()
    {
        if (_box is not { } box) return;
        var lines = new List<WaterfallLine>();
        for (long serial = Math.Max(box.Oldest, Serial - LineCount + 1); serial <= box.Newest; serial++) lines.Add(LineAt((int)(Serial - serial))!);
        SetValue(MeasurementKey, WaterfallMeasurement.Of(lines, box.Start, box.Stop));
        InvalidateVisual();
    }

    private bool BeginBox(Point p, Rect plot)
    {
        if (!plot.Contains(p) || LineCount == 0 || !MeasureOnDrag && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return false;
        (_drawingBox, _boxFrom, _boxHz, _boxSerial) = (true, p, FrequencyAt(p.X), Serial - AgeAt(p.Y, plot));
        return true;
    }

    private bool ContinueBox(Point p, Rect plot)
    {
        if (!_drawingBox) return false;
        if (Math.Abs(p.X - _boxFrom.X) < 3 && Math.Abs(p.Y - _boxFrom.Y) < 3) return true;
        p = new(Math.Clamp(p.X, plot.Left, plot.Right), Math.Clamp(p.Y, plot.Top, plot.Bottom - 0.01));
        double hz = FrequencyAt(p.X), width = ViewSpan / plot.Width;
        // A row can be several lines: all of them are in the box.
        int per = LinesPerRow;
        long at = Serial - AgeAt(p.Y, plot), oldest = Math.Min(at, _boxSerial) / per * per, newest = Math.Max(at, _boxSerial) / per * per + per - 1;
        long first = Serial - LineCount + 1;
        _box = (Math.Min(hz, _boxHz), Math.Max(Math.Max(hz, _boxHz), Math.Min(hz, _boxHz) + width), Math.Clamp(oldest, first, Serial), Math.Clamp(newest, first, Serial));
        SetValue(MeasurementKey, null);
        InvalidateVisual();
        return true;
    }

    private protected override void EndOwnDrag()
    {
        if (!_drawingBox) return;
        _drawingBox = false;
        // A click takes the box away.
        if (Measurement is not null || _box is null) ClearMeasurement();
        else Evaluate();
    }

    internal override bool PressKey(Key key, bool control = false)
    {
        if (key != Key.Escape || _box is null) return base.PressKey(key, control);
        ClearMeasurement();
        return true;
    }

    // ── Drawing ──

    private double RowTop(double row, Rect plot) => Direction == WaterfallDirection.NewestAtTop ? plot.Top + row * RowHeight : plot.Bottom - (row + 1) * RowHeight;

    private protected override void DrawOver(DrawingContext dc, Rect plot)
    {
        if (ShowTimeTrace) DrawTimeTrace(dc, plot);
        if (ShowSpectrumTrace) DrawSpectrumTrace(dc, plot);
        DrawBox(dc, plot);
        base.DrawOver(dc, plot);
    }

    private void DrawBox(DrawingContext dc, Rect plot)
    {
        if (_box is not { } box || box.Newest <= Serial - LineCount) return;
        double top = RowTop(RowOfSerial(box.Newest), plot), bottom = RowTop(RowOfSerial(box.Oldest), plot);
        double y0 = Math.Min(top, bottom), y1 = Math.Max(top, bottom) + RowHeight, x0 = PositionOf(box.Start), x1 = PositionOf(box.Stop);
        if (y1 < plot.Top || y0 > plot.Bottom || x1 < plot.Left || x0 > plot.Right) return;
        var pen = PenOf(CursorBrush, 1.2);
        dc.DrawRectangle(null, pen, new(new Point(Snap(x0), Snap(y0)), new Point(Snap(x1), Snap(y1))));
        if (Measurement is not { } found) return;
        if (found is { HasSignal: true, Center: { } center, Bandwidth: { } bandwidth })
        {
            double half = bandwidth / 2;
            foreach (double hz in new[] { center - half, center + half })
            {
                double x = Snap(PositionOf(hz));
                dc.DrawLine(PenOf(TraceBrush, 1, DashStyles.Dash), new(x, y0), new(x, y1));
            }
        }
        var text = Text(found.Describe(LevelUnit, FrequencyOffset));
        double width = text.Width + 12, height = text.Height + 6;
        // Beside the box, so that it does not hide what it tells about.
        double left = x1 + 6 + width <= plot.Right ? x1 + 6 : x0 - 6 - width >= plot.Left ? x0 - 6 - width : Math.Max(plot.Left, plot.Right - width - 4);
        double y = Math.Clamp(y0, plot.Top, Math.Max(plot.Top, plot.Bottom - height));
        dc.DrawRoundedRectangle(ReadoutBackground, null, new(left, y, width, height), 3, 3);
        dc.DrawText(text, new(left + 6, y + 3));
    }

    private (double Low, double High)? TracedRange(Rect plot)
    {
        double pixel = ViewSpan / plot.Width;
        if (!double.IsNaN(CursorFrequency)) return (CursorFrequency - pixel, CursorFrequency + pixel);
        if (double.IsNaN(TunedFrequency)) return null;
        return PassbandHigh > PassbandLow ? (TunedFrequency + PassbandLow, TunedFrequency + PassbandHigh) : (TunedFrequency - pixel, TunedFrequency + pixel);
    }

    private void DrawTimeTrace(DrawingContext dc, Rect plot)
    {
        if (TracedRange(plot) is not { } range) return;
        double width = Math.Min(140, plot.Width / 4), left = plot.Right - width;
        dc.DrawRectangle(ReadoutBackground, null, new(left, plot.Top, width, plot.Height));
        var points = new List<Point>();
        for (int row = 0; row < _rows; row++)
        {
            var (newest, oldest) = AgesOf(row);
            double level = double.NegativeInfinity;
            for (int age = newest; age <= oldest; age++)
            {
                if (LineAt(age) is not { } line) continue;
                var (from, to) = line.Range(range.Low, range.High);
                for (int i = from; i < to; i++) level = Math.Max(level, line[i]);
            }
            if (double.IsNegativeInfinity(level)) continue;
            double part = Math.Clamp((level - ReferenceLevel + LevelRange) / LevelRange, 0, 1);
            points.Add(new(left + 2 + part * (width - 4), RowTop(row, plot) + RowHeight / 2));
        }
        DrawTrace(dc, points);
    }

    private void DrawSpectrumTrace(DrawingContext dc, Rect plot)
    {
        int age = MousePosition is { } mouse && plot.Contains(mouse) ? AgeAt(mouse.Y, plot) : ScrollOffset;
        if (LineAt(age) is not { } line) return;
        double height = Math.Min(110, plot.Height / 3), top = plot.Bottom - height;
        dc.DrawRectangle(ReadoutBackground, null, new(plot.Left, top, plot.Width, height));
        var work = new Workspace(Math.Max(1, (int)plot.Width));
        line.Project(ViewStart, ViewSpan, work.Columns, Detector, Interpolate, BinAlignment == BinAlignment.Centered, FlattenNoise, ref work.Levels);
        var points = new List<Point>();
        for (int x = 0; x < work.Columns.Length; x++)
        {
            if (float.IsNegativeInfinity(work.Columns[x])) continue;
            double part = Math.Clamp((work.Columns[x] - ReferenceLevel + LevelRange) / LevelRange, 0, 1);
            points.Add(new(plot.Left + x + 0.5, plot.Bottom - 2 - part * (height - 4)));
        }
        DrawTrace(dc, points);
    }

    private void DrawTrace(DrawingContext dc, List<Point> points)
    {
        if (points.Count < 2) return;
        var shape = new StreamGeometry();
        using (var context = shape.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(points, true, false);
        }
        shape.Freeze();
        dc.DrawGeometry(null, PenOf(TraceBrush, 1.2), shape);
    }
}
