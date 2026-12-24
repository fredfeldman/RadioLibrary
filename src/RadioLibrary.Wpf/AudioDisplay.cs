using System.Buffers;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioLibrary;

/// <summary>
/// What <see cref="AudioSpectrum"/> and <see cref="AudioSpectrum3D"/> have in common. Unlike the RF displays they take
/// samples and do the FFT themselves. Feed them with <see cref="Push(ReadOnlySpan{float}, int, int)"/> or <see cref="Feed"/>.
/// </summary>
/// <remarks>
/// They move with the sound and not with the clock: when no more samples come, the picture stands still. Send silence, or
/// call <see cref="Clear"/>, when a squelch closes.
/// </remarks>
public abstract partial class AudioDisplay : Control
{
    private const int MaxPending = 256;

    private readonly record struct Block(float[] Samples, int Count, int SampleRate, int Channels);

    /// <summary>One channel on the screen: its last samples, and the level of each band or bin.</summary>
    private sealed class Channel(int size, int bands)
    {
        public readonly float[] Ring = new float[size];
        public readonly float[] Levels = Silent(bands);
    }

    private protected static float[] Silent(int count)
    {
        var levels = new float[count];
        Array.Fill(levels, -SpectrumMath.LevelLimit);
        return levels;
    }

    private readonly object _lock = new();
    private readonly Queue<Block> _pending = new();
    private bool _scheduled;
    private long _dropped;

    // Null when an option it depends on has changed.
    private AudioAnalysis? _analysis;
    private Channel[] _channels = [];
    private (double Low, double High)[] _bands = [];
    private double[] _gains = [], _weighted = [];
    private bool _full;
    private double _low = 20, _high = 20000;
    private int _next;                  // in the rings
    private double _untilFrame;         // in samples
    private int _part;                  // channels of a sample seen so far, when a block ends inside one
    private readonly float[] _sample = new float[32];

    private Point? _mouse;

    static AudioDisplay()
    {
        ClipToBoundsProperty.OverrideMetadata(typeof(AudioDisplay), new PropertyMetadata(true));
        BackgroundProperty.OverrideMetadata(typeof(AudioDisplay), new FrameworkPropertyMetadata(RfDisplay.Solid(255, 13, 15, 22), FrameworkPropertyMetadataOptions.AffectsRender));
        FocusableProperty.OverrideMetadata(typeof(AudioDisplay), new FrameworkPropertyMetadata(false));
    }

    protected AudioDisplay() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);

    /// <summary>A click on a frequency, to set a notch or a pitch.</summary>
    public event EventHandler<FrequencyClickEventArgs>? FrequencyClick;

    /// <summary>Blocks thrown away because the user interface could not keep up.</summary>
    public long DroppedBlocks => Interlocked.Read(ref _dropped);

    // ── Data ──

    /// <summary>Takes sound. Call it from any thread, with blocks of any size.</summary>
    /// <param name="samples">-1 to 1, the channels taking turns. Copied before this returns.</param>
    /// <param name="sampleRate">0 leaves <see cref="SampleRate"/>; another value sets it.</param>
    /// <param name="channels">0 leaves <see cref="ChannelCount"/>; another value sets it.</param>
    public void Push(ReadOnlySpan<float> samples, int sampleRate = 0, int channels = 0)
    {
        if (samples.IsEmpty) return;
        Check(sampleRate, channels);
        var copy = ArrayPool<float>.Shared.Rent(samples.Length);
        samples.CopyTo(copy);
        Enqueue(new(copy, samples.Length, sampleRate, channels));
    }

    /// <summary>Takes 16-bit sound. Call it from any thread, with blocks of any size.</summary>
    /// <inheritdoc cref="Push(ReadOnlySpan{float}, int, int)"/>
    public void Push(ReadOnlySpan<short> samples, int sampleRate = 0, int channels = 0)
    {
        if (samples.IsEmpty) return;
        Check(sampleRate, channels);
        var copy = ArrayPool<float>.Shared.Rent(samples.Length);
        for (int i = 0; i < samples.Length; i++) copy[i] = samples[i] / 32768f;
        Enqueue(new(copy, samples.Length, sampleRate, channels));
    }

    private static void Check(int sampleRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sampleRate);
        if (channels is < 0 or > 32) throw new ArgumentOutOfRangeException(nameof(channels));
    }

    private void Enqueue(Block block)
    {
        bool schedule;
        lock (_lock)
        {
            if (_pending.Count >= MaxPending)
            {
                ArrayPool<float>.Shared.Return(_pending.Dequeue().Samples);
                Interlocked.Increment(ref _dropped);
            }
            _pending.Enqueue(block);
            schedule = !_scheduled;
            _scheduled = true;
        }
        if (CheckAccess()) TakePending();
        else if (schedule) Dispatcher.BeginInvoke(DispatcherPriority.Background, TakePending);
    }

    private void TakePending()
    {
        bool changed = false;
        while (true)
        {
            Block block;
            lock (_lock)
            {
                if (!_pending.TryDequeue(out block)) { _scheduled = false; break; }
            }
            try
            {
                if (!IsPaused) changed |= Take(block);
            }
            finally { ArrayPool<float>.Shared.Return(block.Samples); }
        }
        if (changed) InvalidateVisual();
    }

    /// <summary>With <see cref="AudioBands.Full"/>, whether the display can show every bin.</summary>
    private protected abstract bool WantsBins { get; }
    private protected abstract bool ShowsBoth { get; }
    /// <summary>The number of channels or bands may have changed, and all levels are gone.</summary>
    private protected virtual void OnReset() { }
    /// <summary>There are new levels.</summary>
    /// <param name="seconds">Of sound since the last ones.</param>
    private protected virtual void OnLevels(double seconds) { }

    /// <summary>Starts again before the next sound or drawing.</summary>
    private protected void Restart() => _analysis = null;

    private protected void Prepare()
    {
        if (_analysis is not null) return;
        int size = FftSize, rate = SampleRate;
        _analysis = new(size, FftWindow);
        double binHz = (double)rate / size;
        _high = Math.Min(MaximumFrequency, rate / 2.0);
        _low = Math.Min(MinimumFrequency, _high / 2);
        _full = Bands == AudioBands.Full && WantsBins;
        if (_full) _bands = [];
        else
        {
            _bands = AudioAnalysis.Bands(Bands, BandCount, FrequencyScale, _low, _high);
            (_low, _high) = (_bands[0].Low, _bands[^1].High);
        }

        _gains = new double[size / 2 + 1];
        for (int i = 0; i < _gains.Length; i++)
        {
            // The bin at 0 Hz has no octave; half a bin will do.
            double hz = Math.Max(i, 0.5) * binHz;
            _gains[i] = Math.Pow(10, (AudioAnalysis.Weight(Weighting, hz) + Slope * Math.Log2(hz / 1000) + LevelOffset) / 10);
        }
        _weighted = new double[_gains.Length];
        int count = ShowsBoth && Channels == AudioChannels.Both && ChannelCount > 1 ? 2 : 1;
        _channels = [.. Enumerable.Range(0, count).Select(_ => new Channel(size, _full ? _gains.Length : _bands.Length))];
        (_next, _untilFrame, _part) = (0, rate / FramesPerSecond, 0);
        OnReset();
    }

    /// <summary>True if there is a new spectrum to draw.</summary>
    private bool Take(Block block)
    {
        if (block.SampleRate > 0 && block.SampleRate != SampleRate) SetCurrentValue(SampleRateProperty, block.SampleRate);
        if (block.Channels > 0 && block.Channels != ChannelCount) SetCurrentValue(ChannelCountProperty, block.Channels);
        Prepare();

        int channels = ChannelCount, size = _analysis!.Size;
        var show = Channels;
        double hop = SampleRate / FramesPerSecond;
        bool changed = false;
        for (int i = 0; i < block.Count; i++)
        {
            float v = block.Samples[i];
            _sample[_part++] = float.IsFinite(v) ? v : 0;
            if (_part < channels) continue;
            _part = 0;
            if (_channels.Length == 2) (_channels[0].Ring[_next], _channels[1].Ring[_next]) = (_sample[0], _sample[1]);
            else
            {
                float mix = 0;
                for (int c = 0; c < channels; c++) mix += _sample[c];
                _channels[0].Ring[_next] = show switch { AudioChannels.Left => _sample[0], AudioChannels.Right => _sample[Math.Min(1, channels - 1)], _ => mix / channels };
            }
            _next = (_next + 1) % size;
            if (--_untilFrame > 0) continue;
            _untilFrame += hop;
            Analyse(hop / SampleRate);
            changed = true;
        }
        return changed;
    }

    private void Analyse(double seconds)
    {
        double attack = AttackTime <= 0 ? 1 : 1 - Math.Exp(-seconds * 1000 / AttackTime);
        double release = ReleaseTime <= 0 ? 1 : 1 - Math.Exp(-seconds * 1000 / ReleaseTime);
        double binHz = (double)SampleRate / _analysis!.Size;
        float bottom = (float)(ReferenceLevel - LevelRange);
        double strongest = 0, frequency = double.NaN;
        foreach (var channel in _channels)
        {
            _analysis.Run(channel.Ring, _next);
            FindPeak(_analysis.Power, binHz, ref strongest, ref frequency);
            for (int i = 0; i < _weighted.Length; i++) _weighted[i] = _analysis.Power[i] * _gains[i];
            for (int b = 0; b < channel.Levels.Length; b++)
            {
                double power = _full ? _weighted[b] : _analysis.InBand(_weighted, binHz, _bands[b].Low, _bands[b].High, BandLevel);
                float level = (float)(10 * Math.Log10(Math.Max(power, 1e-30))), now = channel.Levels[b];
                // Off the scale there is nothing to see: without this, a rise from silence would come late.
                now = Math.Max(now, Math.Min(bottom, level));
                now += (level - now) * (float)(level > now ? attack : release);
                channel.Levels[b] = now;
            }
        }
        SetValue(PeakFrequencyKey, 10 * Math.Log10(Math.Max(strongest, 1e-30)) + LevelOffset < bottom ? double.NaN : frequency);
        OnLevels(seconds);
    }

    private void FindPeak(double[] power, double binHz, ref double strongest, ref double frequency)
    {
        int from = Math.Max(1, (int)Math.Ceiling(_low / binHz)), to = Math.Min(power.Length - 2, (int)(_high / binHz));
        int top = -1;
        for (int i = from; i <= to; i++) if (power[i] > strongest) (strongest, top) = (power[i], i);
        if (top < 0) return;
        // The top of a parabola through the levels of the bin and its neighbours.
        double Log(int i) => Math.Log(Math.Max(power[i], 1e-30));
        double a = Log(top - 1), b = Log(top), c = Log(top + 1), bend = a - 2 * b + c;
        frequency = (top + (bend < -1e-12 ? Math.Clamp((a - c) / (2 * bend), -0.5, 0.5) : 0)) * binHz;
    }

    /// <summary>Forgets all sound.</summary>
    public void Clear()
    {
        _analysis = null;
        _channels = [];
        SetValue(PeakFrequencyKey, double.NaN);
        InvalidateVisual();
    }

    /// <summary>The edges of the bands in Hz. Empty with <see cref="AudioBands.Full"/> as a line.</summary>
    internal IReadOnlyList<(double Low, double High)> BandEdges => _bands;
    /// <summary>The channels on the screen: one, or two with <see cref="AudioChannels.Both"/>.</summary>
    internal int Shown => _channels.Length;
    internal float[] LevelsOf(int channel) => _channels[channel].Levels;

    // ── View ──

    /// <summary>Where the data is drawn, inside the axes. Empty when there is no room.</summary>
    public Rect PlotArea
    {
        get
        {
            var m = PlotMargin;
            double left = Snap(m.Left + AxisWidth), top = Snap(m.Top), right = Snap(ActualWidth - m.Right);
            double bottom = Snap(ActualHeight - m.Bottom - (ShowFrequencyAxis ? Math.Ceiling(FontSize * 1.33) + 4 : 0));
            return right - left < 2 || bottom - top < 2 ? Rect.Empty : new(left, top, right - left, bottom - top);
        }
    }

    private protected double PixelScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private protected double Snap(double v) => Math.Round(v * PixelScale) / PixelScale;

    private protected double PartOf(double hz) => FrequencyScale == FrequencyScale.Linear ? (hz - _low) / (_high - _low) : Math.Log(hz / _low) / Math.Log(_high / _low);

    private double AtPart(double part) => FrequencyScale == FrequencyScale.Linear ? _low + part * (_high - _low) : _low * Math.Pow(_high / _low, part);

    /// <summary>The frequency at a horizontal position in the control.</summary>
    public double FrequencyAt(double x)
    {
        Prepare();
        var plot = PlotArea;
        return plot.IsEmpty ? double.NaN : AtPart((x - plot.Left) / plot.Width);
    }

    /// <summary>The horizontal position of a frequency in the control. It may lie outside the plot.</summary>
    public double PositionOf(double frequency)
    {
        Prepare();
        var plot = PlotArea;
        return plot.IsEmpty ? double.NaN : plot.Left + PartOf(frequency) * plot.Width;
    }

    /// <summary>What the level range takes, from the bottom of the plot.</summary>
    private protected virtual double LevelHeight(Rect plot) => plot.Height;

    private protected double YOf(double level, Rect plot) => plot.Bottom - (level - ReferenceLevel + LevelRange) / LevelRange * LevelHeight(plot);

    // ── Drawing ──

    private protected FormattedText Text(string text, Brush? brush = null) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, brush ?? TextBrush, PixelScale);

    private protected static Pen? PenOf(Brush? brush, DashStyle? dash = null)
    {
        if (brush is null) return null;
        var pen = new Pen(brush, 1) { DashStyle = dash ?? DashStyles.Solid };
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    private protected virtual void FrequencyLine(DrawingContext dc, Pen? pen, double x, Rect plot)
    {
        if (!(x >= plot.Left && x <= plot.Right)) return;
        x = Snap(x) + 0.5 / PixelScale;
        dc.DrawLine(pen, new(x, plot.Top), new(x, plot.Bottom));
    }

    private protected virtual void FrequencyArea(DrawingContext dc, Brush? brush, double x0, double x1, Rect plot) =>
        dc.DrawRectangle(brush, null, new(x0, plot.Top, x1 - x0, plot.Height));

    private protected abstract void DrawData(DrawingContext dc, Rect plot);

    /// <summary>Draws over the data, under the marks.</summary>
    private protected virtual void DrawOver(DrawingContext dc, Rect plot) { }

    /// <summary>Draws a grid of its own instead of the lines of the levels.</summary>
    private protected virtual void DrawLevelGrid(DrawingContext dc, Rect plot) { }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new Rect(RenderSize));
        var plot = PlotArea;
        if (plot.IsEmpty) return;
        Prepare();
        dc.DrawRectangle(PlotBackground, null, plot);
        DrawFrequencyAxis(dc, plot);
        DrawLevelAxis(dc, plot);

        var clip = new RectangleGeometry(plot);
        clip.Freeze();
        dc.PushClip(clip);
        DrawData(dc, plot);
        DrawOver(dc, plot);
        DrawMarks(dc, plot);
        dc.Pop();
    }

    private static string Label(double hz) => hz >= 1000 ? (hz / 1000).ToString("0.###", CultureInfo.InvariantCulture) + "k" : hz.ToString("0.###", CultureInfo.InvariantCulture);

    private void DrawFrequencyAxis(DrawingContext dc, Rect plot)
    {
        var pen = ShowGrid ? PenOf(GridBrush) : null;
        var ticks = new List<(double Hz, bool Label)>();
        if (FrequencyScale == FrequencyScale.Linear)
        {
            double step = SpectrumMath.NiceStep((_high - _low) / Math.Max(1, plot.Width / 60));
            for (double k = Math.Ceiling(_low / step - 1e-9); k * step <= _high * (1 + 1e-9); k++) ticks.Add((k * step, true));
        }
        else
        {
            for (double decade = Math.Pow(10, Math.Floor(Math.Log10(_low))); decade <= _high; decade *= 10)
                for (int m = 1; m <= 9; m++)
                    if (decade * m >= _low && decade * m <= _high) ticks.Add((decade * m, m is 1 or 2 or 5));
        }
        if (pen is not null) foreach (var (hz, _) in ticks) FrequencyLine(dc, pen, PositionOf(hz), plot);
        if (!ShowFrequencyAxis) return;

        var unit = Text("Hz");
        bool unitFits = AxisWidth >= unit.Width + 8;
        if (unitFits) dc.DrawText(unit, new(PlotMargin.Left + 4, plot.Bottom + 2));
        double free = unitFits ? PlotMargin.Left + unit.Width + 8 : 0;
        foreach (var (hz, label) in ticks)
        {
            if (!label) continue;
            var text = Text(Label(hz));
            double left = Math.Min(PositionOf(hz) - text.Width / 2, ActualWidth - text.Width);
            if (left < free) continue;
            dc.DrawText(text, new(left, plot.Bottom + 2));
            free = left + text.Width + 6;
        }
    }

    private void DrawLevelAxis(DrawingContext dc, Rect plot)
    {
        double step = LevelStep, height = LevelHeight(plot);
        bool lines = height == plot.Height;
        if (step <= 0 || LevelRange / step * 4 > height) step = SpectrumMath.NiceStep(LevelRange / Math.Max(1, height / Math.Max(28, FontSize * 2.6)));
        var pen = ShowGrid ? PenOf(GridBrush) : null;
        var unit = Text(LevelUnit ?? "");
        bool labels = AxisWidth >= 1;
        if (ShowGrid && !lines) DrawLevelGrid(dc, plot);
        if (labels) dc.DrawText(unit, new(PlotMargin.Left + 4, plot.Top));
        for (double k = Math.Ceiling((ReferenceLevel - LevelRange) / step - 1e-9); k * step <= ReferenceLevel + step * 1e-9; k++)
        {
            double level = k * step, y = Snap(YOf(level, plot)) + 0.5 / PixelScale;
            if (y < plot.Top - 1) break;
            if (pen is not null && lines) dc.DrawLine(pen, new(plot.Left, y), new(plot.Right, y));
            if (!labels) continue;
            var text = Text((level == 0 ? 0 : level).ToString("0.##", CultureInfo.InvariantCulture));
            double top = Math.Clamp(y - text.Height / 2, 0, Math.Max(0, plot.Bottom - text.Height));
            if (top < plot.Top + unit.Height && plot.Left - 6 - text.Width < PlotMargin.Left + 8 + unit.Width) continue;
            dc.DrawText(text, new(plot.Left - 6 - text.Width, top));
        }
    }

    /// <summary>A line through levels, as one level per column.</summary>
    private protected void LevelLine(float[] levels, Span<float> columns)
    {
        double binHz = (double)SampleRate / _analysis!.Size;
        int band = 0, width = columns.Length;
        double Middle(int b) => (PartOf(_bands[b].Low) + PartOf(_bands[b].High)) / 2;
        for (int x = 0; x < width; x++)
        {
            double level;
            if (_full)
            {
                double from = AtPart((double)x / width) / binHz, to = AtPart((x + 1.0) / width) / binHz;
                int first = (int)Math.Ceiling(from), last = Math.Min(levels.Length - 1, (int)Math.Floor(to));
                if (last > first)
                {
                    level = levels[first];
                    for (int i = first + 1; i <= last; i++) level = Math.Max(level, levels[i]);
                }
                else level = Between(levels, (from + to) / 2);
            }
            else
            {
                // From the middle of one band to the middle of the next.
                double at = (x + 0.5) / width;
                while (band < _bands.Length - 1 && Middle(band + 1) < at) band++;
                level = band == _bands.Length - 1 || at <= Middle(band) ? levels[band] : Between(levels, band + (at - Middle(band)) / (Middle(band + 1) - Middle(band)));
            }
            columns[x] = (float)level;
        }
    }

    /// <summary>The level at a frequency, as text.</summary>
    private protected string? LevelIn(float[] levels, double hz)
    {
        int i = _full ? (int)Math.Round(hz * _analysis!.Size / SampleRate) : Array.FindIndex(_bands, b => hz < b.High);
        return i >= 0 && i < levels.Length && levels[i] > -200 ? levels[i].ToString("0.0", CultureInfo.InvariantCulture) + " " + LevelUnit : null;
    }

    private protected virtual IEnumerable<string> CursorDetails(Point p, double frequency) =>
        _channels.Select(c => LevelIn(c.Levels, frequency)).OfType<string>();

    /// <summary>The frequency that the plot shows at a place.</summary>
    private protected virtual double FrequencyUnder(Point p) => FrequencyAt(p.X);

    /// <summary>A smooth curve through the levels around a position between them.</summary>
    private static double Between(float[] v, double at)
    {
        int i = Math.Clamp((int)at, 0, v.Length - 1);
        double t = Math.Clamp(at - i, 0, 1);
        double a = v[Math.Max(0, i - 1)], b = v[i], c = v[Math.Min(v.Length - 1, i + 1)], d = v[Math.Min(v.Length - 1, i + 2)];
        double curve = b + 0.5 * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
        // It must not swing above a tone that is not there.
        return Math.Clamp(curve, Math.Min(b, c), Math.Max(b, c));
    }

    private void DrawMarks(DrawingContext dc, Rect plot)
    {
        double low = double.IsNaN(FilterLow) ? plot.Left : Math.Clamp(PositionOf(Math.Max(FilterLow, _low)), plot.Left, plot.Right);
        double high = double.IsNaN(FilterHigh) ? plot.Right : Math.Clamp(PositionOf(Math.Clamp(FilterHigh, _low, _high)), plot.Left, plot.Right);
        if (low > plot.Left) FrequencyArea(dc, FilterBrush, plot.Left, low, plot);
        if (high < plot.Right) FrequencyArea(dc, FilterBrush, high, plot.Right, plot);

        foreach (var marker in Markers ?? [])
        {
            if (!(marker.Frequency >= _low && marker.Frequency <= _high)) continue;
            var brush = marker.Brush ?? MarkerBrush;
            double x = PositionOf(marker.Frequency);
            FrequencyLine(dc, PenOf(brush, DashStyles.Dot), x, plot);
            var text = Text(marker.Label, brush);
            dc.DrawText(text, new(x + 4 + text.Width > plot.Right ? x - 4 - text.Width : x + 4, plot.Top + 2));
        }

        if (ShowPeakFrequency && !double.IsNaN(PeakFrequency))
        {
            var text = Text(PeakFrequency.ToString("0.0", CultureInfo.InvariantCulture) + " Hz");
            Readout(dc, text, plot.Right - text.Width - 16, plot.Top + 4);
        }

        if (!ShowCursor || _mouse is not { } mouse || !plot.Contains(mouse)) return;
        FrequencyLine(dc, PenOf(CursorBrush, DashStyles.Dot), PositionOf(FrequencyUnder(mouse)), plot);
        double hz = FrequencyUnder(mouse);
        string content = hz.ToString(hz < 1000 ? "0.0" : "0", CultureInfo.InvariantCulture) + " Hz";
        foreach (string line in CursorDetails(mouse, hz)) content += "\n" + line;
        var read = Text(content);
        double left = mouse.X + 24 + read.Width > plot.Right ? mouse.X - 24 - read.Width : mouse.X + 12;
        Readout(dc, read, Math.Max(plot.Left, left), Math.Clamp(mouse.Y - read.Height - 12, plot.Top, Math.Max(plot.Top, plot.Bottom - read.Height - 6)));
    }

    private void Readout(DrawingContext dc, FormattedText text, double left, double top)
    {
        dc.DrawRoundedRectangle(ReadoutBackground, null, new(left, top, text.Width + 12, text.Height + 6), 3, 3);
        dc.DrawText(text, new(left + 6, top + 3));
    }

    // ── Input ──

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.GetPosition(this);
        if (ShowCursor) InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = null;
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        var p = e.GetPosition(this);
        if (!e.Handled && PlotArea.Contains(p)) FrequencyClick?.Invoke(this, new(FrequencyUnder(p), e.ChangedButton));
    }
}
