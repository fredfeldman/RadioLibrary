using System.Buffers;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioLibrary;

/// <summary>
/// What <see cref="Oscilloscope"/>, <see cref="EyeDiagram"/> and <see cref="ConstellationDisplay"/> have in common: they
/// show samples as they are. Feed them with <see cref="Push"/> or <see cref="Feed"/>.
/// </summary>
/// <remarks>They move with the samples and not with the clock: when no more come, the picture stands still.</remarks>
public abstract class SampleDisplay : Control
{
    private const int MaxPending = 256;

    private readonly record struct Block(float[] Samples, int Count, int SampleRate, int Channels);

    private readonly object _lock = new();
    private readonly Queue<Block> _pending = new();
    private bool _scheduled;
    private long _dropped;
    private int _part;                  // channels of a sample seen so far, when a block ends inside one
    private float _first, _second;

    static SampleDisplay()
    {
        ClipToBoundsProperty.OverrideMetadata(typeof(SampleDisplay), new PropertyMetadata(true));
        BackgroundProperty.OverrideMetadata(typeof(SampleDisplay), new FrameworkPropertyMetadata(RfDisplay.Solid(255, 13, 15, 22), FrameworkPropertyMetadataOptions.AffectsRender));
        FocusableProperty.OverrideMetadata(typeof(SampleDisplay), new FrameworkPropertyMetadata(false));
    }

    private protected SampleDisplay() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);

    /// <param name="restart">Whether what was shown means something else after a change.</param>
    private protected static DependencyProperty Register<TOwner, T>(string name, T value, bool restart = false, Predicate<T>? valid = null) where TOwner : SampleDisplay =>
        DependencyProperty.Register(name, typeof(T), typeof(TOwner),
            new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender, restart ? (d, _) => ((SampleDisplay)d).Restart() : null),
            valid is null ? null : v => valid((T)v));

    private protected T Get<T>(DependencyProperty property) => (T)GetValue(property);

    // ── Options ──

    public static readonly DependencyProperty FeedProperty = DependencyProperty.Register(nameof(Feed), typeof(AudioFeed), typeof(SampleDisplay),
        new PropertyMetadata(null, (d, e) =>
        {
            (e.OldValue as AudioFeed)?.Samples.Detach((SampleDisplay)d);
            (e.NewValue as AudioFeed)?.Samples.Attach((SampleDisplay)d);
        }));
    /// <summary>Where samples come from, for a view model. Or call <see cref="Push"/>.</summary>
    [Category("Data")] public AudioFeed? Feed { get => Get<AudioFeed?>(FeedProperty); set => SetValue(FeedProperty, value); }

    public static readonly DependencyProperty IsPausedProperty = Register<SampleDisplay, bool>(nameof(IsPaused), false);
    /// <summary>Drops what comes in, and keeps the picture.</summary>
    [Category("Data")] public bool IsPaused { get => Get<bool>(IsPausedProperty); set => SetValue(IsPausedProperty, value); }

    public static readonly DependencyProperty SampleRateProperty = Register<SampleDisplay, int>(nameof(SampleRate), 48000, true, v => v > 0);
    [Category("Data")] public int SampleRate { get => Get<int>(SampleRateProperty); set => SetValue(SampleRateProperty, value); }

    public static readonly DependencyProperty ChannelCountProperty = Register<SampleDisplay, int>(nameof(ChannelCount), 1, true, v => v is >= 1 and <= 32);
    /// <summary>In what comes in: 2 for stereo, or for I and Q.</summary>
    [Category("Data")] public int ChannelCount { get => Get<int>(ChannelCountProperty); set => SetValue(ChannelCountProperty, value); }

    public static readonly DependencyProperty RangeProperty = Register<SampleDisplay, double>(nameof(Range), double.NaN, valid: v => double.IsNaN(v) || RfDisplay.Positive(v));
    /// <summary>The value at the edge of the plot. NaN follows the signal.</summary>
    [Category("Scale")] public double Range { get => Get<double>(RangeProperty); set => SetValue(RangeProperty, value); }

    public static readonly DependencyProperty ShowGridProperty = Register<SampleDisplay, bool>(nameof(ShowGrid), true);
    [Category("Look")] public bool ShowGrid { get => Get<bool>(ShowGridProperty); set => SetValue(ShowGridProperty, value); }

    public static readonly DependencyProperty ShowReadoutProperty = Register<SampleDisplay, bool>(nameof(ShowReadout), true);
    /// <summary>Writes the scale or the quality in the corner.</summary>
    [Category("Look")] public bool ShowReadout { get => Get<bool>(ShowReadoutProperty); set => SetValue(ShowReadoutProperty, value); }

    public static readonly DependencyProperty PlotMarginProperty = Register<SampleDisplay, Thickness>(nameof(PlotMargin), new Thickness(6));
    [Category("Look")] public Thickness PlotMargin { get => Get<Thickness>(PlotMarginProperty); set => SetValue(PlotMarginProperty, value); }

    public static readonly DependencyProperty PlotBackgroundProperty = Register<SampleDisplay, Brush?>(nameof(PlotBackground), RfDisplay.Solid(255, 8, 10, 18));
    [Category("Look")] public Brush? PlotBackground { get => Get<Brush?>(PlotBackgroundProperty); set => SetValue(PlotBackgroundProperty, value); }

    public static readonly DependencyProperty TextBrushProperty = Register<SampleDisplay, Brush?>(nameof(TextBrush), RfDisplay.Solid(255, 176, 182, 198));
    [Category("Look")] public Brush? TextBrush { get => Get<Brush?>(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    public static readonly DependencyProperty GridBrushProperty = Register<SampleDisplay, Brush?>(nameof(GridBrush), RfDisplay.Solid(255, 40, 45, 58));
    [Category("Look")] public Brush? GridBrush { get => Get<Brush?>(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    public static readonly DependencyProperty ReadoutBackgroundProperty = Register<SampleDisplay, Brush?>(nameof(ReadoutBackground), RfDisplay.Solid(200, 20, 23, 32));
    [Category("Look")] public Brush? ReadoutBackground { get => Get<Brush?>(ReadoutBackgroundProperty); set => SetValue(ReadoutBackgroundProperty, value); }

    // ── Data ──

    /// <summary>Blocks thrown away because the user interface could not keep up.</summary>
    public long DroppedBlocks => Interlocked.Read(ref _dropped);

    /// <summary>Takes samples. Call it from any thread, with blocks of any size.</summary>
    /// <param name="samples">The channels taking turns. Copied before this returns.</param>
    /// <param name="sampleRate">0 leaves <see cref="SampleRate"/>; another value sets it.</param>
    /// <param name="channels">0 leaves <see cref="ChannelCount"/>; another value sets it.</param>
    public void Push(ReadOnlySpan<float> samples, int sampleRate = 0, int channels = 0)
    {
        if (samples.IsEmpty) return;
        ArgumentOutOfRangeException.ThrowIfNegative(sampleRate);
        if (channels is < 0 or > 32) throw new ArgumentOutOfRangeException(nameof(channels));
        var copy = ArrayPool<float>.Shared.Rent(samples.Length);
        samples.CopyTo(copy);
        bool schedule;
        lock (_lock)
        {
            if (_pending.Count >= MaxPending)
            {
                ArrayPool<float>.Shared.Return(_pending.Dequeue().Samples);
                Interlocked.Increment(ref _dropped);
            }
            _pending.Enqueue(new(copy, samples.Length, sampleRate, channels));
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

    private bool Take(Block block)
    {
        if (block.SampleRate > 0 && block.SampleRate != SampleRate) SetCurrentValue(SampleRateProperty, block.SampleRate);
        if (block.Channels > 0 && block.Channels != ChannelCount) SetCurrentValue(ChannelCountProperty, block.Channels);
        int channels = ChannelCount;
        bool changed = false;
        Begin();
        for (int n = 0; n < block.Count; n++)
        {
            float v = float.IsFinite(block.Samples[n]) ? block.Samples[n] : 0;
            if (_part == 0) _first = _second = v;
            else if (_part == 1) _second = v;
            if (++_part < channels) continue;
            _part = 0;
            changed |= Take(_first, _second);
        }
        return changed;
    }

    /// <summary>Before each block: a time to read the options, which are slow to get for each sample.</summary>
    private protected virtual void Begin() { }

    /// <summary>One sample.</summary>
    /// <param name="second">The same as the first if there is but one channel.</param>
    /// <returns>True if there is something new to draw.</returns>
    private protected abstract bool Take(float first, float second);

    /// <summary>Forgets all samples.</summary>
    private protected abstract void Restart();

    /// <summary>Forgets all samples.</summary>
    public void Clear()
    {
        _part = 0;
        Restart();
        InvalidateVisual();
    }

    // ── Drawing ──

    private protected double PixelScale => VisualTreeHelper.GetDpi(this).DpiScaleX;
    private double Snap(double v) => Math.Round(v * PixelScale) / PixelScale;

    /// <summary>Where the data is drawn. Empty when there is no room.</summary>
    public virtual Rect PlotArea
    {
        get
        {
            var m = PlotMargin;
            double left = Snap(m.Left), top = Snap(m.Top), right = Snap(ActualWidth - m.Right), bottom = Snap(ActualHeight - m.Bottom);
            return right - left < 2 || bottom - top < 2 ? Rect.Empty : new(left, top, right - left, bottom - top);
        }
    }

    private protected FormattedText Text(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, TextBrush, PixelScale);

    private protected static Pen? PenOf(Brush? brush)
    {
        if (brush is null) return null;
        var pen = new Pen(brush, 1);
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    /// <summary>A line of the grid, at parts of the plot from 0 to 1.</summary>
    private protected void GridLine(DrawingContext dc, Rect plot, Pen? pen, double part, bool upright)
    {
        double half = 0.5 / PixelScale;
        double x = Math.Min(Snap(plot.Left + part * plot.Width), plot.Right - 2 * half) + half, y = Math.Min(Snap(plot.Top + part * plot.Height), plot.Bottom - 2 * half) + half;
        if (upright) dc.DrawLine(pen, new(x, plot.Top), new(x, plot.Bottom));
        else dc.DrawLine(pen, new(plot.Left, y), new(plot.Right, y));
    }

    private protected abstract void DrawGrid(DrawingContext dc, Rect plot, Pen? pen);
    /// <param name="width">In pixels of the screen, as the height.</param>
    private protected abstract void DrawData(DrawingContext dc, Rect plot, int width, int height);
    private protected abstract string? Readout { get; }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new Rect(RenderSize));
        var plot = PlotArea;
        if (plot.IsEmpty) return;
        dc.DrawRectangle(PlotBackground, null, plot);
        if (ShowGrid) DrawGrid(dc, plot, PenOf(GridBrush));
        var clip = new RectangleGeometry(plot);
        clip.Freeze();
        dc.PushClip(clip);
        DrawData(dc, plot, Math.Max(1, (int)Math.Round(plot.Width * PixelScale)), Math.Max(1, (int)Math.Round(plot.Height * PixelScale)));
        if (ShowReadout && Readout is { Length: > 0 } readout)
        {
            var text = Text(readout);
            dc.DrawRoundedRectangle(ReadoutBackground, null, new(plot.Left + 3, plot.Top + 3, text.Width + 12, text.Height + 6), 3, 3);
            dc.DrawText(text, new(plot.Left + 9, plot.Top + 6));
        }
        dc.Pop();
    }
}
