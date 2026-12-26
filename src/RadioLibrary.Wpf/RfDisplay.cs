using System.Buffers;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioLibrary;

/// <summary>A click on a frequency.</summary>
public sealed class FrequencyClickEventArgs(double frequency, MouseButton button) : EventArgs
{
    /// <summary>In Hz, before <see cref="RfDisplay.TuningStep"/>.</summary>
    public double Frequency { get; } = frequency;
    public MouseButton Button { get; } = button;
    /// <summary>True keeps the display from tuning.</summary>
    public bool Handled { get; set; }
}

/// <summary>
/// What <see cref="RfSpectrum"/> and <see cref="RfWaterfall"/> have in common: the bins that come in, the part of the
/// span in view, its frequency axis, tuning, marks and the mouse. Frequencies are in Hz and levels in dB throughout.
/// </summary>
public abstract partial class RfDisplay : Control
{
    private const int MaxPending = 256;
    private const double AxisGap = 4, GrabWidth = 5;

    private readonly record struct Frame(float[] Levels, int Count, double Center, double Span, DateTime Time);

    private enum Drag { None, Click, Pan, Tune, Retune, PassbandLow, PassbandHigh, Own }

    private readonly object _lock = new();
    private readonly Queue<Frame> _pending = new();
    private bool _scheduled;
    private float[] _levels = [];
    private long _dropped;

    private Drag _drag;
    private Point _dragStart;
    private double _dragPan, _dragCenter;
    private Point? _mouse;

    private protected Point? MousePosition => _mouse;

    static RfDisplay()
    {
        FocusableProperty.OverrideMetadata(typeof(RfDisplay), new FrameworkPropertyMetadata(true));
        ClipToBoundsProperty.OverrideMetadata(typeof(RfDisplay), new PropertyMetadata(true));
        BackgroundProperty.OverrideMetadata(typeof(RfDisplay), new FrameworkPropertyMetadata(Solid(255, 13, 15, 22), FrameworkPropertyMetadataOptions.AffectsRender));
        FontSizeProperty.OverrideMetadata(typeof(RfDisplay), new FrameworkPropertyMetadata(11.0,
            FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((RfDisplay)d).OnViewChanged()));
    }

    protected RfDisplay()
    {
        FocusVisualStyle = null;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    /// <summary>A click with any button, before the display tunes to it.</summary>
    public event EventHandler<FrequencyClickEventArgs>? FrequencyClick;

    // ── Data ──

    /// <summary>Spectra thrown away because the user interface could not keep up.</summary>
    public long DroppedFrames => Interlocked.Read(ref _dropped);

    /// <summary>
    /// Shows one spectrum at the present <see cref="CenterFrequency"/> and <see cref="Span"/>. Call it from any thread.
    /// A program that retunes while spectra are on their way should give their own centre and span instead.
    /// </summary>
    /// <param name="levels">dB per bin, lowest frequency first. Copied before this returns.</param>
    public void Push(ReadOnlySpan<float> levels) => Push(levels, double.NaN, double.NaN);

    /// <summary>Shows one spectrum with the centre and span it was taken at. Call it from any thread.</summary>
    /// <param name="time">Null is now.</param>
    public void Push(ReadOnlySpan<float> levels, double centerHz, double spanHz, DateTime? time = null)
    {
        if (levels.IsEmpty) return;
        if (double.IsInfinity(centerHz)) throw new ArgumentOutOfRangeException(nameof(centerHz));
        if (spanHz <= 0 || double.IsInfinity(spanHz)) throw new ArgumentOutOfRangeException(nameof(spanHz));

        var copy = ArrayPool<float>.Shared.Rent(levels.Length);
        levels.CopyTo(copy);
        var frame = new Frame(copy, levels.Length, centerHz, spanHz, time?.ToUniversalTime() ?? DateTime.UtcNow);
        bool schedule;
        lock (_lock)
        {
            if (_pending.Count >= MaxPending)
            {
                ArrayPool<float>.Shared.Return(_pending.Dequeue().Levels);
                Interlocked.Increment(ref _dropped);
            }
            _pending.Enqueue(frame);
            schedule = !_scheduled;
            _scheduled = true;
        }
        if (CheckAccess()) TakePending();
        // One call at a time is on its way, however many spectra come in. Input goes first, so the mouse stays quick.
        else if (schedule) Dispatcher.BeginInvoke(DispatcherPriority.Background, TakePending);
    }

    private void TakePending()
    {
        while (true)
        {
            Frame frame;
            lock (_lock)
            {
                if (!_pending.TryDequeue(out frame)) { _scheduled = false; break; }
            }
            try
            {
                if (!IsPaused && AcceptsFrames) Take(frame);
            }
            finally { ArrayPool<float>.Shared.Return(frame.Levels); }
        }
        InvalidateVisual();
    }

    /// <summary>False throws away what comes in.</summary>
    private protected virtual bool AcceptsFrames => true;

    private void Take(Frame frame)
    {
        if (_levels.Length != frame.Count) _levels = new float[frame.Count];
        float offset = (float)LevelOffset;
        for (int i = 0; i < _levels.Length; i++)
        {
            float v = frame.Levels[i] + offset;
            // NaN fails the first test, and becomes the lowest level too.
            _levels[i] = v > -SpectrumMath.LevelLimit ? Math.Min(v, SpectrumMath.LevelLimit) : -SpectrumMath.LevelLimit;
        }

        double center = double.IsNaN(frame.Center) ? CenterFrequency : frame.Center;
        double span = double.IsNaN(frame.Span) ? Span : frame.Span;
        OnFrame(_levels, SpectrumMath.FirstBinStart(center, span, frame.Count, BinAlignment), span / frame.Count, frame.Time);

        double floor = SpectrumMath.NoiseFloor(FloorSource), before = NoiseFloor;
        // Follows slow changes smoothly, and a jump such as a gain step at once.
        floor = double.IsNaN(before) || Math.Abs(floor - before) > 6 ? floor : before + (floor - before) * 0.1;
        SetValue(NoiseFloorKey, floor);
        if (AutoLevel)
        {
            double top = Math.Round(floor - AutoLevelMargin + LevelRange);
            // Two dB of play, or the whole waterfall would be coloured again with every flicker.
            if (Math.Abs(top - ReferenceLevel) >= 2) SetCurrentValue(ReferenceLevelProperty, top);
        }
    }

    /// <summary>The bins to estimate the noise from.</summary>
    private protected virtual ReadOnlySpan<float> FloorSource => _levels;

    /// <summary>One spectrum, on the thread of the user interface.</summary>
    /// <param name="start">In Hz, where bin 0 starts.</param>
    /// <param name="time">UTC.</param>
    protected abstract void OnFrame(ReadOnlySpan<float> levels, double start, double binHz, DateTime time);

    /// <summary>The bins fall on other pixels or in other colours than before.</summary>
    protected virtual void OnViewChanged() { }

    /// <summary>Forgets all spectra.</summary>
    public virtual void Clear()
    {
        SetValue(NoiseFloorKey, double.NaN);
        InvalidateVisual();
    }

    // ── View ──

    /// <summary>In Hz, the width of the view.</summary>
    public double ViewSpan => Span / Zoom;
    /// <summary>In Hz, the left edge of the view.</summary>
    public double ViewStart => CenterFrequency + PanOffset - ViewSpan / 2;

    private double ClampPan(double pan)
    {
        double most = Math.Max(0, (Span - ViewSpan) / 2);
        return Math.Clamp(pan, -most, most);
    }

    /// <summary>Shows the whole span.</summary>
    public void ResetView()
    {
        SetCurrentValue(ZoomProperty, 1.0);
        SetCurrentValue(PanOffsetProperty, 0.0);
    }

    /// <summary>Shows this range, as far as the span and <see cref="MaxZoom"/> allow.</summary>
    public void ShowRange(double startHz, double stopHz)
    {
        if (!(stopHz > startHz)) throw new ArgumentException("The range must end above its start.");
        SetCurrentValue(ZoomProperty, Math.Clamp(Span / (stopHz - startHz), 1, MaxZoom));
        SetCurrentValue(PanOffsetProperty, ClampPan((startHz + stopHz) / 2 - CenterFrequency));
    }

    /// <summary>Zooms, and keeps <paramref name="aroundHz"/> at its place on the screen.</summary>
    public void ZoomBy(double factor, double aroundHz)
    {
        double part = (aroundHz - ViewStart) / ViewSpan;
        double zoom = Math.Clamp(Zoom * factor, 1, MaxZoom), span = Span / zoom;
        SetCurrentValue(ZoomProperty, zoom);
        SetCurrentValue(PanOffsetProperty, ClampPan(aroundHz - part * span + span / 2 - CenterFrequency));
    }

    /// <summary>The frequency at a horizontal position in the control.</summary>
    public double FrequencyAt(double x) => ViewStart + (x - PlotArea.Left) / PlotArea.Width * ViewSpan;

    /// <summary>The horizontal position of a frequency in the control. It may lie outside the plot.</summary>
    public double PositionOf(double frequency) => PlotArea.Left + (frequency - ViewStart) / ViewSpan * PlotArea.Width;

    /// <summary>Where the data is drawn, inside the axes. Empty when there is no room.</summary>
    public Rect PlotArea
    {
        get
        {
            var m = PlotMargin;
            double left = m.Left + AxisWidth, top = m.Top, right = ActualWidth - m.Right, bottom = ActualHeight - m.Bottom;
            double axis = Math.Ceiling(FontSize * 1.33) + AxisGap;
            if (FrequencyAxis == FrequencyAxisPlacement.Top) top += axis;
            if (FrequencyAxis == FrequencyAxisPlacement.Bottom) bottom -= axis;
            left = Snap(left); top = Snap(top); right = Snap(right); bottom = Snap(bottom);
            return right - left < 2 || bottom - top < 2 ? Rect.Empty : new(left, top, right - left, bottom - top);
        }
    }

    private protected double PixelScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private protected double Snap(double v) => Math.Round(v * PixelScale) / PixelScale;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        OnViewChanged();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        OnViewChanged();
        InvalidateVisual();
    }

    // ── Drawing ──

    /// <summary>Draws the data. The clip is the plot.</summary>
    protected abstract void DrawData(DrawingContext dc, Rect plot);

    /// <summary>Draws the left axis and its grid lines, under the data.</summary>
    protected virtual void DrawLeftAxis(DrawingContext dc, Rect plot) { }

    /// <summary>Second line of the readout under the mouse.</summary>
    protected virtual string CursorDetail(Point mouse, Rect plot) => "";

    private protected virtual bool GridOverData => false;

    private protected FormattedText Text(string text, Brush? brush = null) => new(text, CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, brush ?? TextBrush, PixelScale);

    private protected static Pen? PenOf(Brush? brush, double thickness = 1, DashStyle? dash = null)
    {
        if (brush is null) return null;
        var pen = new Pen(brush, thickness) { DashStyle = dash ?? DashStyles.Solid, LineJoin = PenLineJoin.Bevel };
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    /// <summary>Draws a frequency through the plot.</summary>
    /// <param name="x">Where it meets the frequency axis.</param>
    private protected virtual void FrequencyLine(DrawingContext dc, Pen? pen, double x, Rect plot)
    {
        if (x < plot.Left - 1 || x > plot.Right + 1) return;
        x = Snap(x) + 0.5 / PixelScale;
        dc.DrawLine(pen, new(x, plot.Top), new(x, plot.Bottom));
    }

    /// <summary>Draws a range of frequencies through the plot.</summary>
    private protected virtual void FrequencyArea(DrawingContext dc, Brush? brush, double x0, double x1, Rect plot) =>
        dc.DrawRectangle(brush, null, new(x0, plot.Top, x1 - x0, plot.Height));

    /// <summary>Draws over the data, under the marks. The clip is the plot.</summary>
    private protected virtual void DrawOver(DrawingContext dc, Rect plot) { }

    private protected void HorizontalLine(DrawingContext dc, Pen? pen, double y, Rect plot)
    {
        y = Snap(y) + 0.5 / PixelScale;
        dc.DrawLine(pen, new(plot.Left, y), new(plot.Right, y));
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new Rect(RenderSize));
        var plot = PlotArea;
        if (plot.IsEmpty) return;

        dc.DrawRectangle(PlotBackground, null, plot);
        var clip = new RectangleGeometry(plot);
        clip.Freeze();

        void Data()
        {
            dc.PushClip(clip);
            DrawData(dc, plot);
            dc.Pop();
        }

        if (GridOverData) Data();
        DrawFrequencyAxis(dc, plot);
        DrawLeftAxis(dc, plot);
        if (!GridOverData) Data();

        dc.PushClip(clip);
        DrawOver(dc, plot);
        if (ShowMarks) DrawMarks(dc, plot);
        if (ShowCenterLine) FrequencyLine(dc, PenOf(GridBrush, 1, DashStyles.Dash), PositionOf(CenterFrequency), plot);
        DrawTuning(dc, plot);
        DrawCursor(dc, plot);
        dc.Pop();
    }

    private double AxisZero => FrequencyAxisMode switch
    {
        FrequencyAxisMode.RelativeToCenter => CenterFrequency,
        FrequencyAxisMode.RelativeToTuned when !double.IsNaN(TunedFrequency) => TunedFrequency,
        _ => -FrequencyOffset,
    };

    private FrequencyUnit AxisUnit => FrequencyUnit != FrequencyUnit.Auto ? FrequencyUnit
        : SpectrumMath.UnitFor(Math.Max(Math.Abs(ViewStart - AxisZero), Math.Abs(ViewStart + ViewSpan - AxisZero)));

    private void DrawFrequencyAxis(DrawingContext dc, Rect plot)
    {
        double step = FrequencyStep;
        if (step <= 0 || ViewSpan / step * 12 > plot.Width) step = SpectrumMath.NiceStep(ViewSpan / Math.Max(1, plot.Width / FrequencyLabelSpacing));
        double zero = AxisZero, start = ViewStart - zero;
        var unit = AxisUnit;
        var pen = ShowGrid ? PenOf(GridBrush) : null;
        bool labels = FrequencyAxis != FrequencyAxisPlacement.None;
        var name = Text(SpectrumMath.Name(unit));
        double y = FrequencyAxis == FrequencyAxisPlacement.Top ? plot.Top - name.Height - 1 : plot.Bottom + 2;
        bool nameFits = AxisWidth >= name.Width + 8;
        double free = nameFits ? PlotMargin.Left + 4 + name.Width + 4 : 0;
        if (labels && nameFits) dc.DrawText(name, new(PlotMargin.Left + 4, y));

        for (double k = Math.Ceiling(start / step - 1e-9); k * step <= start + ViewSpan + step * 1e-9; k++)
        {
            double x = PositionOf(k * step + zero);
            if (pen is not null) FrequencyLine(dc, pen, x, plot);
            if (!labels) continue;
            var text = Text(SpectrumMath.Format(k * step, step, unit));
            double left = Math.Min(x - text.Width / 2, ActualWidth - text.Width);
            if (left < free) continue;
            dc.DrawText(text, new(left, y));
            free = left + text.Width + 6;
        }
    }

    private void DrawMarks(DrawingContext dc, Rect plot)
    {
        double start = ViewStart, stop = start + ViewSpan;
        var labels = new List<(FormattedText Text, double X)>();
        if (Bands is { } bands)
        {
            foreach (var band in bands)
            {
                if (band.Stop < start || band.Start > stop || !(band.Stop > band.Start)) continue;
                double x0 = Math.Max(plot.Left, PositionOf(band.Start)), x1 = Math.Min(plot.Right, PositionOf(band.Stop));
                FrequencyArea(dc, band.Brush ?? BandBrush, x0, Math.Max(x0 + 1, x1), plot);
                if (!ShowMarkLabels || band.Label.Length == 0) continue;
                var text = Text(band.Label);
                if (text.Width + 6 < x1 - x0) labels.Add((text, (x0 + x1 - text.Width) / 2));
            }
        }
        if (Markers is { } markers)
        {
            foreach (var marker in markers)
            {
                if (marker.Frequency < start || marker.Frequency > stop) continue;
                var brush = marker.Brush ?? MarkerBrush;
                double x = PositionOf(marker.Frequency);
                FrequencyLine(dc, PenOf(brush, 1, DashStyles.Dot), x, plot);
                if (!ShowMarkLabels || marker.Label.Length == 0) continue;
                var text = Text(marker.Label, brush);
                labels.Add((text, x + 4 + text.Width > plot.Right ? x - 4 - text.Width : x + 4));
            }
        }

        // Each label takes the first row in which it covers no other.
        var rows = new List<List<(double Left, double Right)>>();
        foreach (var (text, x) in labels.OrderBy(l => l.X))
        {
            int row = 0;
            while (row < rows.Count && rows[row].Any(o => x < o.Right + 4 && x + text.Width > o.Left - 4)) row++;
            if ((row + 1) * (text.Height + 1) > plot.Height / 2) continue;
            if (row == rows.Count) rows.Add([]);
            rows[row].Add((x, x + text.Width));
            dc.DrawText(text, new(x, plot.Top + 2 + row * (text.Height + 1)));
        }
    }

    private void DrawTuning(DrawingContext dc, Rect plot)
    {
        double tuned = TunedFrequency;
        if (double.IsNaN(tuned)) return;
        if (PassbandHigh > PassbandLow)
        {
            double x0 = Math.Max(plot.Left, PositionOf(tuned + PassbandLow)), x1 = Math.Min(plot.Right, PositionOf(tuned + PassbandHigh));
            if (x1 > x0) FrequencyArea(dc, PassbandBrush, x0, x1, plot);
        }
        FrequencyLine(dc, PenOf(TuningBrush, 1.5), PositionOf(tuned), plot);
    }

    private void DrawCursor(DrawingContext dc, Rect plot)
    {
        if (!ShowCursor || double.IsNaN(CursorFrequency)) return;
        FrequencyLine(dc, PenOf(CursorBrush, 1, DashStyles.Dot), PositionOf(CursorFrequency), plot);
        if (_mouse is not { } mouse || !plot.Contains(mouse)) return;
        string detail = CursorDetail(mouse, plot);
        DrawReadout(dc, plot, FormatFrequency(CursorFrequency) + (detail.Length > 0 ? "\n" + detail : ""), mouse);
    }

    /// <summary>A frequency as the axis has it, to the pixel.</summary>
    private protected string FormatFrequency(double hz)
    {
        double value = hz - AxisZero, pixel = ViewSpan / Math.Max(1, PlotArea.Width);
        var unit = FrequencyUnit != FrequencyUnit.Auto ? FrequencyUnit : AxisUnit;
        return $"{SpectrumMath.Format(value, SpectrumMath.NiceStep(pixel), unit)} {SpectrumMath.Name(unit)}";
    }

    /// <summary>Text in a box beside a point, inside the plot.</summary>
    private protected void DrawReadout(DrawingContext dc, Rect plot, string content, Point at)
    {
        var text = Text(content);
        double w = text.Width + 12, h = text.Height + 6;
        double x = at.X + 12 + w > plot.Right ? at.X - 12 - w : at.X + 12;
        double y = Math.Clamp(at.Y - h - 6, plot.Top, Math.Max(plot.Top, plot.Bottom - h));
        x = Math.Max(plot.Left, x);
        dc.DrawRoundedRectangle(ReadoutBackground, null, new(x, y, w, h), 3, 3);
        dc.DrawText(text, new(x + 6, y + 3));
    }

    // ── Input ──

    /// <summary>Offers a press of the left button to the display itself. True starts a drag of its own.</summary>
    private protected virtual bool BeginOwnDrag(Point p, Rect plot) => false;
    private protected virtual void ContinueOwnDrag(Point p, Rect plot) { }
    private protected virtual void EndOwnDrag() { }
    private protected virtual Cursor? OwnCursor(Point p, Rect plot) => null;
    /// <summary>The frequency that the plot shows at a place.</summary>
    private protected virtual double FrequencyUnder(Point p) => FrequencyAt(p.X);
    /// <summary>The wheel over the left axis.</summary>
    private protected virtual void WheelAxis(double notches, Point p, bool control) { }

    private protected bool OverLeftAxis(Point p, Rect plot) => AllowAxisDrag && p.X < plot.Left && p.Y >= plot.Top && p.Y <= plot.Bottom;

    private double SnapToStep(double hz)
    {
        // Steps count on the frequency the user reads.
        double step = TuningStep;
        return step <= 0 ? hz : Math.Round((hz + FrequencyOffset) / step) * step - FrequencyOffset;
    }

    private void Tune(double hz) => SetCurrentValue(TunedFrequencyProperty, SnapToStep(hz));

    /// <summary>Moves <see cref="TunedFrequency"/> by steps, and the view after it.</summary>
    private void TuneBy(double steps)
    {
        if (double.IsNaN(TunedFrequency) || PlotArea.IsEmpty) return;
        double step = TuningStep > 0 ? TuningStep : ViewSpan / PlotArea.Width;
        Tune(TunedFrequency + steps * step);
        if (TunedFrequency < ViewStart || TunedFrequency > ViewStart + ViewSpan)
            SetCurrentValue(PanOffsetProperty, ClampPan(TunedFrequency - CenterFrequency));
    }

    private Drag PassbandEdge(Point p, Rect plot)
    {
        if (!AllowPassbandDrag || double.IsNaN(TunedFrequency) || PassbandHigh <= PassbandLow || !plot.Contains(p)) return Drag.None;
        double low = PositionOf(TunedFrequency + PassbandLow), high = PositionOf(TunedFrequency + PassbandHigh);
        // Too narrow to tell its edges apart: leave the clicks for tuning.
        if (high - low < 3 * GrabWidth) return Drag.None;
        return Math.Abs(p.X - low) <= GrabWidth ? Drag.PassbandLow : Math.Abs(p.X - high) <= GrabWidth ? Drag.PassbandHigh : Drag.None;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        var plot = PlotArea;
        if (e.Handled || plot.IsEmpty) return;
        var p = e.GetPosition(this);
        Focus();
        if (e.ChangedButton != MouseButton.Left)
        {
            if (plot.Contains(p)) FrequencyClick?.Invoke(this, new(FrequencyUnder(p), e.ChangedButton));
            return;
        }

        if (!Press(p)) return;
        CaptureMouse();
        e.Handled = true;
    }

    // The mouse without its events, so that tests can use it.

    /// <summary>The left button goes down. True starts a click or a drag.</summary>
    internal bool Press(Point p)
    {
        var plot = PlotArea;
        _drag = BeginOwnDrag(p, plot) ? Drag.Own : PassbandEdge(p, plot);
        if (_drag == Drag.None && plot.Contains(p)) _drag = Drag.Click;
        (_dragStart, _dragPan, _dragCenter) = (p, PanOffset, CenterFrequency);
        return _drag != Drag.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Move(e.GetPosition(this));
    }

    internal void Move(Point p)
    {
        var plot = PlotArea;
        if (plot.IsEmpty) return;
        _mouse = p;

        if (_drag == Drag.Click && Math.Abs(p.X - _dragStart.X) >= SystemParameters.MinimumHorizontalDragDistance)
            _drag = DragAction switch { DragAction.Pan => Drag.Pan, DragAction.Tune => Drag.Tune, DragAction.Retune => Drag.Retune, _ => Drag.Click };

        double moved = (p.X - _dragStart.X) / plot.Width * ViewSpan;
        switch (_drag)
        {
            case Drag.Pan: SetCurrentValue(PanOffsetProperty, ClampPan(_dragPan - moved)); break;
            case Drag.Tune: Tune(FrequencyUnder(p)); break;
            case Drag.Retune: SetCurrentValue(CenterFrequencyProperty, SnapToStep(_dragCenter - moved)); break;
            case Drag.PassbandLow: SetCurrentValue(PassbandLowProperty, Math.Min(FrequencyAt(p.X) - TunedFrequency, PassbandHigh - ViewSpan / plot.Width)); break;
            case Drag.PassbandHigh: SetCurrentValue(PassbandHighProperty, Math.Max(FrequencyAt(p.X) - TunedFrequency, PassbandLow + ViewSpan / plot.Width)); break;
            case Drag.Own: ContinueOwnDrag(p, plot); break;
        }

        SetCurrentValue(CursorFrequencyProperty, plot.Contains(p) ? FrequencyUnder(p) : double.NaN);
        if (_drag == Drag.None)
            SetCurrentValue(CursorProperty, OwnCursor(p, plot) ?? (PassbandEdge(p, plot) != Drag.None ? Cursors.SizeWE : plot.Contains(p) ? Cursors.Cross : null));
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != MouseButton.Left || _drag == Drag.None) return;
        e.Handled = true;
        // First, because losing the capture ends a drag.
        Release();
        ReleaseMouseCapture();
    }

    internal void Release()
    {
        bool click = _drag == Drag.Click, own = _drag == Drag.Own;
        _drag = Drag.None;
        if (own) EndOwnDrag();
        if (click && !PlotArea.IsEmpty) Click(FrequencyUnder(_dragStart));
    }

    internal void Click(double frequency)
    {
        var args = new FrequencyClickEventArgs(frequency, MouseButton.Left);
        FrequencyClick?.Invoke(this, args);
        if (ClickToTune && !args.Handled) Tune(frequency);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag == Drag.Own) EndOwnDrag();
        _drag = Drag.None;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = null;
        SetCurrentValue(CursorFrequencyProperty, double.NaN);
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!e.Handled) e.Handled = Wheel(e.GetPosition(this), e.Delta / 120.0, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    internal bool Wheel(Point p, double notches, bool control)
    {
        var plot = PlotArea;
        if (plot.IsEmpty) return false;
        if (OverLeftAxis(p, plot))
        {
            WheelAxis(notches, p, control);
            return true;
        }
        var action = WheelAction;
        if (action == WheelAction.None || !plot.Contains(p)) return false;
        if (control) action = action == WheelAction.Zoom ? WheelAction.Tune : WheelAction.Zoom;
        if (action == WheelAction.Zoom) ZoomBy(Math.Pow(1.25, notches), FrequencyUnder(p));
        else TuneBy(notches);
        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        double many = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1, middle = ViewStart + ViewSpan / 2;
        switch (e.Key)
        {
            case Key.Left when !double.IsNaN(TunedFrequency): TuneBy(-many); break;
            case Key.Right when !double.IsNaN(TunedFrequency): TuneBy(many); break;
            case Key.Add or Key.OemPlus: ZoomBy(1.25, middle); break;
            case Key.Subtract or Key.OemMinus: ZoomBy(0.8, middle); break;
            case Key.Home: ResetView(); break;
            default: return;
        }
        e.Handled = true;
    }
}
