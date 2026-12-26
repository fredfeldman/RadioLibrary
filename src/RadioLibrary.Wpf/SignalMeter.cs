using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioLibrary;

/// <summary>
/// A signal meter in S-units, dBm or dB over the noise, as a bar or with a needle. While transmitting it shows power and SWR.
/// </summary>
/// <remarks>A radio without calibration gives dB of full scale. Set <see cref="LevelOffset"/> to what makes dBm of it.</remarks>
public class SignalMeter : Control
{
    // The brushes come first: the properties below use them as defaults, and statics initialise in order.
    private static readonly Brush DefaultText = RfDisplay.Solid(255, 190, 200, 215);
    private static readonly Brush DefaultBar = RfDisplay.Solid(255, 80, 200, 120);
    private static readonly Brush DefaultHigh = RfDisplay.Solid(255, 240, 90, 70);
    private static readonly Brush DefaultTrack = RfDisplay.Solid(255, 34, 39, 52);
    private static readonly Brush DefaultPeak = RfDisplay.Solid(255, 255, 215, 90);

    /// <summary>Half the angle that the needle swings over, in degrees.</summary>
    private const double Swing = 50;

    private readonly MeterMovement _main = new(), _swr = new();
    private readonly DispatcherTimer _timer;
    private long _last;

    static SignalMeter()
    {
        FocusableProperty.OverrideMetadata(typeof(SignalMeter), new FrameworkPropertyMetadata(false));
        ClipToBoundsProperty.OverrideMetadata(typeof(SignalMeter), new PropertyMetadata(true));
        BackgroundProperty.OverrideMetadata(typeof(SignalMeter), new FrameworkPropertyMetadata(RfDisplay.Solid(255, 13, 15, 22), FrameworkPropertyMetadataOptions.AffectsRender));
        PaddingProperty.OverrideMetadata(typeof(SignalMeter), new FrameworkPropertyMetadata(new Thickness(12, 6, 12, 6), FrameworkPropertyMetadataOptions.AffectsRender));
    }

    public SignalMeter()
    {
        _timer = new(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) =>
        {
            double seconds = Stopwatch.GetElapsedTime(_last).TotalSeconds;
            _last = Stopwatch.GetTimestamp();
            Advance(Math.Min(seconds, 0.25));
        };
        IsVisibleChanged += (_, _) => Wake();
        Unloaded += (_, _) => _timer.Stop();
        Loaded += (_, _) => Wake();
    }

    private static DependencyProperty Register<T>(string name, T value, Predicate<T>? valid = null, bool restart = false) =>
        DependencyProperty.Register(name, typeof(T), typeof(SignalMeter), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) =>
        {
            var meter = (SignalMeter)d;
            // A peak in S-units means nothing in watts.
            if (restart) { meter._main.Reset(); meter._swr.Reset(); }
            meter.Wake();
        }), valid is null ? null : v => valid((T)v));

    private static bool NotNaN(double v) => !double.IsNaN(v);

    // ── Data ──

    public static readonly DependencyProperty LevelProperty = Register(nameof(Level), double.NaN, v => !double.IsPositiveInfinity(v));
    /// <summary>In dB: <c>Receiver.SignalLevel</c>, or what the radio tells. NaN is nothing.</summary>
    [Category("Data")] public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    public static readonly DependencyProperty LevelOffsetProperty = Register(nameof(LevelOffset), 0.0, RfDisplay.Finite);
    /// <summary>In dB, added to <see cref="Level"/> to make dBm of it.</summary>
    [Category("Data")] public double LevelOffset { get => (double)GetValue(LevelOffsetProperty); set => SetValue(LevelOffsetProperty, value); }

    public static readonly DependencyProperty NoiseFloorProperty = Register(nameof(NoiseFloor), double.NaN);
    /// <summary>In dB as <see cref="Level"/> is, the noise in the same filter. For <see cref="MeterUnit.Snr"/>.</summary>
    [Category("Data")] public double NoiseFloor { get => (double)GetValue(NoiseFloorProperty); set => SetValue(NoiseFloorProperty, value); }

    public static readonly DependencyProperty IsTransmittingProperty = Register(nameof(IsTransmitting), false, restart: true);
    /// <summary>Shows <see cref="Power"/> and <see cref="Swr"/> instead of the level.</summary>
    [Category("Data")] public bool IsTransmitting { get => (bool)GetValue(IsTransmittingProperty); set => SetValue(IsTransmittingProperty, value); }

    public static readonly DependencyProperty PowerProperty = Register(nameof(Power), 0.0, NotNaN);
    /// <summary>In watts.</summary>
    [Category("Data")] public double Power { get => (double)GetValue(PowerProperty); set => SetValue(PowerProperty, value); }

    public static readonly DependencyProperty SwrProperty = Register(nameof(Swr), double.NaN);
    /// <summary>1 or more. NaN if the radio does not tell.</summary>
    [Category("Data")] public double Swr { get => (double)GetValue(SwrProperty); set => SetValue(SwrProperty, value); }

    // ── Scale ──

    public static readonly DependencyProperty UnitProperty = Register(nameof(Unit), MeterUnit.SUnits, restart: true);
    [Category("Scale")] public MeterUnit Unit { get => (MeterUnit)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    public static readonly DependencyProperty S9LevelProperty = Register(nameof(S9Level), -73.0, RfDisplay.Finite);
    /// <summary>In dBm: -73 below 30 MHz, and -93 above.</summary>
    [Category("Scale")] public double S9Level { get => (double)GetValue(S9LevelProperty); set => SetValue(S9LevelProperty, value); }

    public static readonly DependencyProperty MinimumProperty = Register(nameof(Minimum), double.NaN, RfDisplay.FiniteOrNaN);
    /// <summary>The left end for dBm and SNR. NaN is -130 dBm, or 0 dB.</summary>
    [Category("Scale")] public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }

    public static readonly DependencyProperty MaximumProperty = Register(nameof(Maximum), double.NaN, RfDisplay.FiniteOrNaN);
    /// <summary>The right end for dBm and SNR. NaN is -10 dBm, or 60 dB.</summary>
    [Category("Scale")] public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    public static readonly DependencyProperty MaximumPowerProperty = Register(nameof(MaximumPower), 100.0, RfDisplay.Positive);
    /// <summary>In watts, the right end while transmitting.</summary>
    [Category("Scale")] public double MaximumPower { get => (double)GetValue(MaximumPowerProperty); set => SetValue(MaximumPowerProperty, value); }

    // ── Movement ──

    public static readonly DependencyProperty AttackTimeProperty = Register(nameof(AttackTime), 30.0, RfDisplay.NotNegative);
    /// <summary>In milliseconds, on the way up.</summary>
    [Category("Movement")] public double AttackTime { get => (double)GetValue(AttackTimeProperty); set => SetValue(AttackTimeProperty, value); }

    public static readonly DependencyProperty ReleaseTimeProperty = Register(nameof(ReleaseTime), 250.0, RfDisplay.NotNegative);
    /// <summary>In milliseconds, on the way down.</summary>
    [Category("Movement")] public double ReleaseTime { get => (double)GetValue(ReleaseTimeProperty); set => SetValue(ReleaseTimeProperty, value); }

    public static readonly DependencyProperty ShowPeakProperty = Register(nameof(ShowPeak), true);
    [Category("Movement")] public bool ShowPeak { get => (bool)GetValue(ShowPeakProperty); set => SetValue(ShowPeakProperty, value); }

    public static readonly DependencyProperty PeakHoldTimeProperty = Register(nameof(PeakHoldTime), 1000.0, RfDisplay.NotNegative);
    /// <summary>In milliseconds, before the peak falls.</summary>
    [Category("Movement")] public double PeakHoldTime { get => (double)GetValue(PeakHoldTimeProperty); set => SetValue(PeakHoldTimeProperty, value); }

    public static readonly DependencyProperty PeakFallProperty = Register(nameof(PeakFall), 0.4, RfDisplay.NotNegative);
    /// <summary>In parts of the scale per second. 0 keeps the peak until <see cref="ClearPeak"/>.</summary>
    [Category("Movement")] public double PeakFall { get => (double)GetValue(PeakFallProperty); set => SetValue(PeakFallProperty, value); }

    // ── Look ──

    public static readonly DependencyProperty MeterStyleProperty = Register(nameof(MeterStyle), MeterStyle.Bar);
    [Category("Look")] public MeterStyle MeterStyle { get => (MeterStyle)GetValue(MeterStyleProperty); set => SetValue(MeterStyleProperty, value); }

    public static readonly DependencyProperty ShowValueProperty = Register(nameof(ShowValue), true);
    /// <summary>Writes the value out as well.</summary>
    [Category("Look")] public bool ShowValue { get => (bool)GetValue(ShowValueProperty); set => SetValue(ShowValueProperty, value); }

    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush), DefaultText);
    [Category("Look")] public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    public static readonly DependencyProperty BarBrushProperty = Register<Brush?>(nameof(BarBrush), DefaultBar);
    [Category("Look")] public Brush? BarBrush { get => (Brush?)GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }

    public static readonly DependencyProperty HighBrushProperty = Register<Brush?>(nameof(HighBrush), DefaultHigh);
    /// <summary>Over S9, and a bad SWR.</summary>
    [Category("Look")] public Brush? HighBrush { get => (Brush?)GetValue(HighBrushProperty); set => SetValue(HighBrushProperty, value); }

    public static readonly DependencyProperty TrackBrushProperty = Register<Brush?>(nameof(TrackBrush), DefaultTrack);
    /// <summary>The part of the bar that is not lit.</summary>
    [Category("Look")] public Brush? TrackBrush { get => (Brush?)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    public static readonly DependencyProperty PeakBrushProperty = Register<Brush?>(nameof(PeakBrush), DefaultPeak);
    [Category("Look")] public Brush? PeakBrush { get => (Brush?)GetValue(PeakBrushProperty); set => SetValue(PeakBrushProperty, value); }

    // ── Values ──

    private double Dbm => Level + LevelOffset;
    private (double Low, double High) Range
    {
        get
        {
            var (low, high) = Unit == MeterUnit.Snr ? (0.0, 60.0) : (-130.0, -10.0);
            return (double.IsNaN(Minimum) ? low : Minimum, double.IsNaN(Maximum) ? high : Maximum);
        }
    }

    /// <summary>Where the hand wants to be, from 0 to 1.</summary>
    internal double Target
    {
        get
        {
            if (IsTransmitting) return MeterScale.PowerPart(Power, MaximumPower);
            double part = Unit switch
            {
                MeterUnit.SUnits => MeterScale.SPart(Dbm - S9Level),
                MeterUnit.Snr => MeterScale.LinearPart(Level - NoiseFloor, Range.Low, Range.High),
                _ => MeterScale.LinearPart(Dbm, Range.Low, Range.High),
            };
            return double.IsNaN(part) ? 0 : part;
        }
    }

    private double SwrTarget => double.IsNaN(Swr) || !IsTransmitting ? 0 : MeterScale.SwrPart(Swr);
    internal double Position => _main.Position;
    internal double Peak => _main.Peak;

    /// <summary>The value in words: S7, S9+20 dB, -83 dBm, 12 dB, or 50 W.</summary>
    public string ValueText
    {
        get
        {
            if (IsTransmitting) return string.Create(CultureInfo.InvariantCulture, $"{Power:0.#} W") + (double.IsNaN(Swr) ? "" : double.IsInfinity(Swr) || Swr > 99 ? "  SWR \u221e" : string.Create(CultureInfo.InvariantCulture, $"  SWR {Swr:0.0}"));
            double value = Unit == MeterUnit.Snr ? Level - NoiseFloor : Dbm;
            if (!double.IsFinite(value)) return "---";
            return Unit switch
            {
                MeterUnit.SUnits => MeterScale.SText(value - S9Level) + (value - S9Level >= 0.5 ? " dB" : ""),
                MeterUnit.Snr => string.Create(CultureInfo.InvariantCulture, $"{value:0} dB"),
                _ => string.Create(CultureInfo.InvariantCulture, $"{value:0} dBm"),
            };
        }
    }

    /// <summary>Lets go of the peak.</summary>
    public void ClearPeak()
    {
        double at = _main.Position;
        _main.Reset();
        _main.Advance(at, 0, 0, 0, 0, 0);
        InvalidateVisual();
    }

    // ── Movement ──

    private void Wake()
    {
        if (!IsVisible) { _timer.Stop(); return; }
        if (_timer.IsEnabled) return;
        _last = Stopwatch.GetTimestamp();
        _timer.Start();
    }

    internal void Advance(double seconds)
    {
        bool moving = _main.Advance(Target, seconds, AttackTime, ReleaseTime, PeakHoldTime, PeakFall);
        moving |= _swr.Advance(SwrTarget, seconds, AttackTime, ReleaseTime, PeakHoldTime, PeakFall);
        // A peak that never falls needs no timer.
        if (!moving || PeakFall == 0 && _main.Position == Target && _swr.Position == SwrTarget) _timer.Stop();
        InvalidateVisual();
    }

    // ── Drawing ──

    private double PixelScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private FormattedText Text(string text, double size, Brush? brush) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), size, brush ?? TextBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size constraint)
    {
        var wanted = MeterStyle == MeterStyle.Needle ? new Size(220, 120) : new Size(260, 2 * FontSize * 1.4 + 14 + Padding.Top + Padding.Bottom);
        return new(Math.Min(wanted.Width, constraint.Width), Math.Min(wanted.Height, constraint.Height));
    }

    private IEnumerable<MeterScale.Tick> Ticks => IsTransmitting ? MeterScale.PowerTicks(MaximumPower)
        : Unit == MeterUnit.SUnits ? MeterScale.STicks() : MeterScale.LinearTicks(Range.Low, Range.High);

    private double HighFrom => !IsTransmitting && Unit == MeterUnit.SUnits ? MeterScale.SPart(0) : 1;

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new(RenderSize));
        var area = new Rect(RenderSize);
        double width = area.Width - Padding.Left - Padding.Right, height = area.Height - Padding.Top - Padding.Bottom;
        if (width < 20 || height < 10) return;
        area = new(Padding.Left, Padding.Top, width, height);
        if (MeterStyle == MeterStyle.Needle) DrawNeedle(dc, area);
        else DrawBars(dc, area);
    }

    private bool ShowsSwr => IsTransmitting && !double.IsNaN(Swr);

    private void DrawBars(DrawingContext dc, Rect area)
    {
        double line = FontSize * 1.4;
        if (ShowValue)
        {
            var value = Text(ValueText, FontSize * 1.1, null);
            dc.DrawText(value, new(area.Right - value.WidthIncludingTrailingWhitespace, area.Top));
            string name = IsTransmitting ? "TX" : Unit switch { MeterUnit.SUnits => "S", MeterUnit.Snr => "SNR", _ => "dBm" };
            dc.DrawText(Text(name, FontSize * 1.1, IsTransmitting ? HighBrush : null), area.TopLeft);
            area = new(area.Left, area.Top + line, area.Width, Math.Max(0, area.Height - line));
        }
        if (!ShowsSwr) { DrawBar(dc, area, Ticks, _main, HighFrom); return; }
        double half = area.Height / 2;
        DrawBar(dc, new(area.Left, area.Top, area.Width, half), Ticks, _main, HighFrom);
        DrawBar(dc, new(area.Left, area.Top + half, area.Width, half), MeterScale.SwrTicks(), _swr, MeterScale.SwrPart(3));
    }

    private void DrawBar(DrawingContext dc, Rect area, IEnumerable<MeterScale.Tick> ticks, MeterMovement movement, double highFrom)
    {
        double labels = FontSize * 1.3, bar = Math.Min(14, area.Height - labels);
        if (bar < 2) (labels, bar) = (0, area.Height);
        double top = Snap(area.Top + labels), bottom = Snap(area.Top + labels + bar);
        double X(double part) => Snap(area.Left + part * area.Width);
        void Fill(Brush? brush, double from, double to) { if (to > from) dc.DrawRectangle(brush, null, new(new Point(X(from), top), new Point(X(to), bottom))); }

        Fill(TrackBrush, 0, 1);
        Fill(BarBrush, 0, Math.Min(movement.Position, highFrom));
        Fill(HighBrush, highFrom, movement.Position);
        if (labels > 0)
        {
            double free = double.NegativeInfinity;
            foreach (var tick in ticks)
            {
                if (tick.Label is null) continue;
                var text = Text(tick.Label, FontSize * 0.85, tick.High ? HighBrush : null);
                double w = text.WidthIncludingTrailingWhitespace, x = Math.Clamp(X(tick.Part) - w / 2, area.Left, Math.Max(area.Left, area.Right - w));
                if (x < free) continue;
                dc.DrawText(text, new(x, top - text.Height - 1));
                free = x + w + 3;
            }
            foreach (var tick in ticks) dc.DrawRectangle(Background, null, new(X(tick.Part), top, 1 / PixelScale, bottom - top));
        }
        if (ShowPeak && movement.Peak > 0) dc.DrawRectangle(PeakBrush, null, new(Math.Min(X(movement.Peak), X(1) - 2), top, 2, bottom - top));
    }

    private void DrawNeedle(DrawingContext dc, Rect area)
    {
        double label = FontSize * 1.4, sin = Math.Sin(Swing * Math.PI / 180), cos = Math.Cos(Swing * Math.PI / 180);
        double bottom = ShowValue ? FontSize * 1.7 : 0;
        // The arc fits the width, and what it rises fits the height above the text.
        double radius = Math.Min((area.Width / 2 - label * 0.6) / sin, Math.Max(area.Height - label - bottom, 4) / (1 - cos * 0.62));
        if (radius < 10) return;
        var pivot = new Point(area.Left + area.Width / 2, area.Top + label + radius);
        double cut = radius * cos * 0.62;       // the needle is hidden below this height over the pivot

        Point At(double part, double r)
        {
            double angle = (part * 2 - 1) * Swing * Math.PI / 180;
            return new(pivot.X + r * Math.Sin(angle), pivot.Y - r * Math.Cos(angle));
        }
        void Arc(double r, double from, double to, Pen pen)
        {
            if (to <= from || r <= 0) return;
            var figure = new StreamGeometry();
            using (var context = figure.Open())
            {
                context.BeginFigure(At(from, r), false, false);
                context.ArcTo(At(to, r), new(r, r), 0, false, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, pen, figure);
        }

        Arc(radius, 0, HighFrom, new(TextBrush, 1.5));
        Arc(radius, HighFrom, 1, new(HighBrush, 3));
        foreach (var tick in Ticks)
        {
            var brush = tick.High ? HighBrush : TextBrush;
            dc.DrawLine(new(brush, tick.Label is null ? 1 : 1.5), At(tick.Part, radius), At(tick.Part, radius - (tick.Label is null ? 4 : 7)));
            if (tick.Label is null) continue;
            var text = Text(tick.Label, FontSize * 0.85, brush);
            var p = At(tick.Part, radius + text.Height * 0.62);
            dc.DrawText(text, new(p.X - text.WidthIncludingTrailingWhitespace / 2, p.Y - text.Height / 2));
        }

        if (ShowsSwr)
        {
            double r = Math.Max(1, radius - FontSize * 2.4);
            Arc(r, 0, MeterScale.SwrPart(3), new(TextBrush, 1.5));
            Arc(r, MeterScale.SwrPart(3), 1, new(HighBrush, 3));
            foreach (var tick in MeterScale.SwrTicks())
            {
                if (tick.Label is null) continue;
                var text = Text(tick.Label, FontSize * 0.75, tick.High ? HighBrush : TextBrush);
                var p = At(tick.Part, r + text.Height * 0.55);
                dc.DrawText(text, new(p.X - text.WidthIncludingTrailingWhitespace / 2, p.Y - text.Height / 2));
            }
            Hand(_swr.Position, r, HighBrush, 1.5);
        }
        if (ShowPeak && _main.Peak > _main.Position) Hand(_main.Peak, radius, PeakBrush, 1, radius - 10);
        Hand(_main.Position, radius, BarBrush, 2);

        if (!ShowValue) return;
        var value = Text((IsTransmitting ? "TX  " : "") + ValueText, FontSize * 1.1, null);
        dc.DrawText(value, new(pivot.X - value.WidthIncludingTrailingWhitespace / 2, pivot.Y - cut + 2));

        void Hand(double part, double length, Brush? brush, double thickness, double from = double.NaN)
        {
            double angle = (part * 2 - 1) * Swing * Math.PI / 180;
            if (double.IsNaN(from)) from = cut / Math.Cos(angle);
            if (length > from) dc.DrawLine(new(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, At(part, from), At(part, length - 1));
        }
    }

    private double Snap(double v) => Math.Round(v * PixelScale) / PixelScale;
}
