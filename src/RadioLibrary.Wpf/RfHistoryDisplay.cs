using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioLibrary;

/// <summary>What a waterfall does with time.</summary>
public enum WaterfallState
{
    /// <summary>Shows the newest line, and receives.</summary>
    Live,
    /// <summary>Stands still. What comes in meanwhile is kept, and can be looked at later.</summary>
    Paused,
    /// <summary>Receives nothing more, so that the past is not pushed out. It can still be looked at.</summary>
    Stopped,
    /// <summary>Plays the past again, at <see cref="RfHistoryDisplay.ReviewSpeed"/>.</summary>
    Review,
}

/// <summary>What the colours of a waterfall tell.</summary>
public enum WaterfallMode
{
    /// <summary>The level itself.</summary>
    Level,
    /// <summary>How far it is above the noise of its own line. Changes of gain and bursts of noise go away.</summary>
    AboveNoise,
    /// <summary>How far it is above what is usual at its frequency. What is there for more than about four fifths of the time goes away, and what comes and goes stands out.</summary>
    Changes,
    /// <summary>The difference to a reference, see <see cref="RfHistoryDisplay.TakeReference"/>. No change is the middle of the palette.</summary>
    Difference,
}

/// <summary>
/// What <see cref="RfWaterfall"/> and <see cref="RfWaterfall3D"/> have in common: the lines of the past, moving through
/// them, and what their colours tell.
/// </summary>
public abstract class RfHistoryDisplay : RfDisplay
{
    public static readonly DependencyProperty LinesPerSecondProperty = Register<RfHistoryDisplay, double>(nameof(LinesPerSecond), 0, Redraw.No, valid: NotNegative);
    /// <summary>The speed. 0 makes a line of every spectrum; otherwise the spectra of a line are joined by <see cref="LineDetector"/>.</summary>
    [Category("Waterfall")] public double LinesPerSecond { get => Get<double>(LinesPerSecondProperty); set => SetValue(LinesPerSecondProperty, value); }

    public static readonly DependencyProperty LineDetectorProperty = Register<RfHistoryDisplay, Detector>(nameof(LineDetector), Detector.Peak, Redraw.No);
    /// <summary>Peak keeps short bursts, Average brings out weak steady signals.</summary>
    [Category("Waterfall")] public Detector LineDetector { get => Get<Detector>(LineDetectorProperty); set => SetValue(LineDetectorProperty, value); }

    public static readonly DependencyProperty HistoryLinesProperty = Register<RfHistoryDisplay, int>(nameof(HistoryLines), 2048, Redraw.Data, valid: v => v is >= 1 and <= 1_000_000, changed: d => d.ResizeHistory());
    /// <summary>How many lines to keep. Each takes two bytes per bin.</summary>
    [Category("Time")] public int HistoryLines { get => Get<int>(HistoryLinesProperty); set => SetValue(HistoryLinesProperty, value); }

    public static readonly DependencyProperty StateProperty = Register<RfHistoryDisplay, WaterfallState>(nameof(State), WaterfallState.Live, twoWay: true, changed: d => d.OnStateChanged());
    /// <summary>
    /// Live, paused, stopped or playing the past. Looking back with <see cref="ScrollOffset"/> pauses a live one, and
    /// going back to 0 makes it live again. After <see cref="WaterfallState.Stopped"/>, only Live receives again.
    /// </summary>
    [Category("Time")] public WaterfallState State { get => Get<WaterfallState>(StateProperty); set => SetValue(StateProperty, value); }

    public static readonly DependencyProperty ScrollOffsetProperty = Register<RfHistoryDisplay, int>(nameof(ScrollOffset), 0, Redraw.Data, twoWay: true,
        coerce: (d, v) => Math.Clamp((int)v, 0, Math.Max(0, ((RfHistoryDisplay)d)._count - 1)), changed: d => d.OnScrolled());
    /// <summary>In lines, how far back the view looks. Above 0 the picture stands still while new lines are kept.</summary>
    [Category("Time")] public int ScrollOffset { get => Get<int>(ScrollOffsetProperty); set => SetValue(ScrollOffsetProperty, value); }

    /// <summary>The most that <see cref="TimeZoom"/> stretches or squeezes.</summary>
    private const double MaxTimeZoom = 64;

    public static readonly DependencyProperty TimeZoomProperty = Register<RfHistoryDisplay, double>(nameof(TimeZoom), 1, Redraw.Data, twoWay: true, valid: Positive,
        coerce: (_, v) => Math.Clamp((double)v, 1 / MaxTimeZoom, MaxTimeZoom), changed: d => d.HistoryChanged?.Invoke());
    /// <summary>
    /// 2 shows half the time twice as large, and 0.5 twice the time in the same place: from 1/64 to 64. Rows are whole pixels,
    /// so that small steps may change nothing. When several lines share a row, <see cref="RfDisplay.Detector"/> tells what it shows of them.
    /// </summary>
    [Category("Time")] public double TimeZoom { get => Get<double>(TimeZoomProperty); set => SetValue(TimeZoomProperty, value); }

    public static readonly DependencyProperty ReviewSpeedProperty = Register<RfHistoryDisplay, double>(nameof(ReviewSpeed), 1, valid: v => v is >= 0.01 and <= 1000, changed: d => d.HistoryChanged?.Invoke());
    /// <summary>How fast the past is played: 1 is as it was received. While signals come in, only more than 1 catches up.</summary>
    [Category("Time")] public double ReviewSpeed { get => Get<double>(ReviewSpeedProperty); set => SetValue(ReviewSpeedProperty, value); }

    public static readonly DependencyProperty ReviewLoopProperty = Register<RfHistoryDisplay, bool>(nameof(ReviewLoop), false, Redraw.No, changed: d => d.HistoryChanged?.Invoke());
    /// <summary>Begins the review again at its end, instead of going live.</summary>
    [Category("Time")] public bool ReviewLoop { get => Get<bool>(ReviewLoopProperty); set => SetValue(ReviewLoopProperty, value); }

    public static readonly DependencyProperty ShowStateProperty = Register<RfHistoryDisplay, bool>(nameof(ShowState), true);
    /// <summary>Tells in a corner that this is not live, and how far back it is.</summary>
    [Category("Time")] public bool ShowState { get => Get<bool>(ShowStateProperty); set => SetValue(ShowStateProperty, value); }

    public static readonly DependencyProperty ModeProperty = Register<RfHistoryDisplay, WaterfallMode>(nameof(Mode), WaterfallMode.Level, Redraw.Data, changed: d =>
    {
        if (d.Mode == WaterfallMode.Difference && d._reference.Count == 0) d.TakeReference();
        d.HistoryChanged?.Invoke();
    });
    /// <summary>
    /// What the colours tell. In all but <see cref="WaterfallMode.Level"/> they start at 0 dB and go up to <see cref="RfDisplay.LevelRange"/>,
    /// or with <see cref="WaterfallMode.Difference"/> from half of it below to half above. It works on the past too.
    /// </summary>
    [Category("Analysis")] public WaterfallMode Mode { get => Get<WaterfallMode>(ModeProperty); set => SetValue(ModeProperty, value); }

    public static readonly DependencyProperty FlattenNoiseProperty = Register<RfHistoryDisplay, bool>(nameof(FlattenNoise), false, Redraw.Data, changed: d => d.FindUnevenness());
    /// <summary>
    /// Shows the noise level where the receiver makes it uneven, in the past too. This is for the look only: the readout and
    /// measurements keep the levels as received. <see cref="WaterfallMode.Difference"/> leaves it out, as the reference is just as uneven.
    /// </summary>
    [Category("Look")] public bool FlattenNoise { get => Get<bool>(FlattenNoiseProperty); set => SetValue(FlattenNoiseProperty, value); }

    private protected RfHistoryDisplay()
    {
        _timer = new(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(30) };
        _timer.Tick += (_, _) =>
        {
            // After the program was held up, go on from here.
            double seconds = Math.Min(_clock.Elapsed.TotalSeconds, 0.5);
            _clock.Restart();
            Advance(seconds);
        };
        // A running timer would keep a display alive that nobody shows any more.
        Loaded += (_, _) => RunTimer();
        Unloaded += (_, _) => _timer.Stop();
    }

    // ── The lines ──

    private WaterfallLine?[] _lines = new WaterfallLine?[2048];
    private int _newest = -1, _count;
    private readonly LineJoiner _joiner = new();

    /// <summary>Lines kept at present.</summary>
    public int LineCount => _count;

    /// <summary>The number of the newest line, counted from the first ever.</summary>
    private protected long Serial { get; private set; }

    /// <summary>Lines, the place or the state have changed.</summary>
    internal event Action? HistoryChanged;
    private protected void TellHistory() => HistoryChanged?.Invoke();

    private protected WaterfallLine? LineAt(int age) => age < 0 || age >= _count ? null : _lines[(_newest - age + _lines.Length) % _lines.Length];

    // Each line keeps how uneven its noise was, so that lines of the past stay as they are when that changes.
    private readonly NoiseShape _noise = new();
    private WaterfallLine? _noiseFrom;
    private DateTime _noiseTime;
    private double _noiseBinHz;
    private float[] _noiseRoom = [];

    private void FindUnevenness(WaterfallLine line)
    {
        // Another width of the span has other filters.
        if (line.BinHz != _noiseBinHz) _noise.Reset();
        // Slow lines still need several, as one alone tells little.
        line.AddTo(_noise, Math.Clamp((line.Time - _noiseTime).TotalSeconds, 0, 0.3), ref _noiseRoom);
        line.Unevenness = _noise.Shape;
        (_noiseFrom, _noiseTime, _noiseBinHz) = (line, line.Time, line.BinHz);
    }

    /// <summary>For all lines there are. When they are many, those next to each other share it, so that this takes no time.</summary>
    private void FindUnevenness()
    {
        _noise.Reset();
        if (!FlattenNoise) return;
        int each = _count / 500 + 1;
        for (int age = _count - 1; age >= 0; age--)
        {
            var line = LineAt(age)!;
            if (age == _count - 1 || age % each == 0 || line.BinHz != _noiseFrom!.BinHz || line.Bins != _noiseFrom.Bins) FindUnevenness(line);
            else line.Unevenness = _noiseFrom.Unevenness;
        }
    }

    /// <summary>How many rows of lines fit into the view.</summary>
    private protected abstract int RowsInView { get; }
    /// <summary>How many lines share a row when time is squeezed.</summary>
    private protected abstract int LinesPerRow { get; }
    private protected int LinesInView => (int)Math.Min(int.MaxValue, (long)RowsInView * LinesPerRow);

    // Lines share a row by their number, not by their age. So a row stays as it is while the picture moves.

    /// <summary>The number of the newest line in view.</summary>
    private protected long ViewSerial => Serial - ScrollOffset;

    /// <summary>The row that a line lies in, counted from the newest side of the view.</summary>
    private protected int RowOfSerial(long serial) => (int)Math.Clamp(ViewSerial / LinesPerRow - Math.Max(serial, 0) / LinesPerRow, int.MinValue, int.MaxValue);
    private protected int RowOf(int age) => RowOfSerial(Serial - age);

    /// <summary>The ages of the lines in a row. Some may not be there.</summary>
    private protected (int Newest, int Oldest) AgesOf(int row)
    {
        int per = LinesPerRow;
        long first = (ViewSerial / per - row) * per;
        return ((int)(Serial - Math.Min(first + per - 1, ViewSerial)), (int)(Serial - first));
    }

    /// <summary>What it takes to turn lines into levels per column, read once, because other threads may not read the options.</summary>
    private protected readonly record struct Projection(double Start, double Span, Detector Detector, bool Interpolate, bool FillTop, bool Flatten, WaterfallMode Mode, float Zero, float[]? Background);

    private bool Flattens => FlattenNoise && Mode != WaterfallMode.Difference;

    /// <summary>Room to work in, one for each thread.</summary>
    private protected class Room
    {
        public float[] Levels = [], Row = [];
    }

    private protected Projection CurrentProjection(int width) =>
        new(ViewStart, ViewSpan, Detector, Interpolate, BinAlignment == BinAlignment.Centered, Flattens, Mode, (float)LevelZero, Usual(width));

    /// <summary>What a row shows in each column. False if it has no line.</summary>
    private protected bool ProjectRow((int Newest, int Oldest) ages, in Projection by, Span<float> columns, Room room)
    {
        int had = 0;
        if (by.Detector == Detector.Sample && LineAt((ages.Newest + ages.Oldest) / 2) is not null) ages.Newest = ages.Oldest = (ages.Newest + ages.Oldest) / 2;
        for (int age = ages.Newest; age <= ages.Oldest; age++)
        {
            if (LineAt(age) is not { } line) continue;
            if (had > 0 && room.Row.Length != columns.Length) room.Row = new float[columns.Length];
            var into = had == 0 ? columns : room.Row;
            line.Project(by.Start, by.Span, into, by.Detector, by.Interpolate, by.FillTop, by.Flatten, ref room.Levels);
            Relate(into, line.Floor, by.Mode, by.Zero, by.Background);
            if (had++ == 0) continue;
            for (int x = 0; x < columns.Length; x++)
            {
                float a = columns[x], b = into[x];
                columns[x] = float.IsNegativeInfinity(a) ? b : float.IsNegativeInfinity(b) ? a : by.Detector switch
                {
                    Detector.Peak => Math.Max(a, b),
                    Detector.Minimum => Math.Min(a, b),
                    Detector.Average => a + (b - a) / had,
                    _ => a,
                };
            }
        }
        return had > 0;
    }

    /// <summary>The line of a row to tell about at a frequency: the strongest there, as the row shows it.</summary>
    private protected WaterfallLine? LineOf(int row, double hz)
    {
        var (newest, oldest) = AgesOf(row);
        WaterfallLine? best = null;
        for (int age = newest; age <= oldest; age++)
        {
            if (LineAt(age) is not { } line) continue;
            if (best is null || Detector == Detector.Peak && line.LevelAt(hz) > best.LevelAt(hz)) best = line;
        }
        return best;
    }

    /// <summary>True while <see cref="ScrollOffset"/> changes but the same lines stay in view.</summary>
    private protected bool HoldPicture { get; private set; }

    /// <summary>The view has moved on by one line, which comes in at its newest side.</summary>
    private protected virtual void OnLineShown() { }

    private void ResizeHistory()
    {
        var lines = new WaterfallLine?[HistoryLines];
        int keep = Math.Min(_count, lines.Length);
        for (int age = 0; age < keep; age++) lines[keep - 1 - age] = LineAt(age);
        (_lines, _count, _newest) = (lines, keep, keep - 1);
        Quietly(() => CoerceValue(ScrollOffsetProperty));
        HistoryChanged?.Invoke();
    }

    /// <summary>Forgets all lines. The state and the reference stay.</summary>
    public override void Clear()
    {
        Array.Clear(_lines);
        (_newest, _count) = (-1, 0);
        _joiner.Reset();
        _noise.Reset();
        Quietly(() => SetCurrentValue(ScrollOffsetProperty, 0));
        OnViewChanged();
        base.Clear();
        HistoryChanged?.Invoke();
    }

    private protected override bool AcceptsFrames => _receives;

    protected override void OnFrame(ReadOnlySpan<float> levels, double start, double binHz, DateTime time)
    {
        if (!_joiner.Add(levels, start, binHz, time, LinesPerSecond, LineDetector, out var joined)) return;
        bool full = _count == _lines.Length;
        _newest = (_newest + 1) % _lines.Length;
        _count = Math.Min(_count + 1, _lines.Length);
        Serial++;
        var line = _lines[_newest] ??= new();
        line.Store(joined, start, binHz, time);
        if (FlattenNoise) FindUnevenness(line);
        if (Mode == WaterfallMode.Difference && _reference.Count == 0) TakeReference();

        int offset = ScrollOffset, next = Math.Min(offset + 1, _count - 1);
        if (State == WaterfallState.Live && offset == 0) OnLineShown();
        else if (next == offset) OnViewChanged();
        else
        {
            // The view stays on its lines, until the oldest of them is gone.
            HoldPicture = !(full && offset + LinesInView >= _count);
            Quietly(() => SetCurrentValue(ScrollOffsetProperty, next));
            HoldPicture = false;
        }
        HistoryChanged?.Invoke();
    }

    /// <summary>When the line shown at the newest side was received, in UTC. Null without lines.</summary>
    public DateTime? ViewTime => LineAt(ScrollOffset)?.Time;

    /// <summary>When the newest line kept was received, in UTC. Null without lines.</summary>
    public DateTime? NewestTime => LineAt(0)?.Time;

    // ── Moving through time ──

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private bool _receives = true, _quiet;
    private double _credit;

    /// <summary>Moves without a change of <see cref="State"/>.</summary>
    private void Quietly(Action action)
    {
        bool before = _quiet;
        _quiet = true;
        try { action(); }
        finally { _quiet = before; }
    }

    private void OnScrolled()
    {
        if (_quiet) return;
        if (State == WaterfallState.Live && ScrollOffset > 0) SetCurrentValue(StateProperty, WaterfallState.Paused);
        else if (State == WaterfallState.Paused && ScrollOffset == 0) SetCurrentValue(StateProperty, AtTheEnd);
        HistoryChanged?.Invoke();
    }

    private WaterfallState AtTheEnd => _receives ? WaterfallState.Live : WaterfallState.Stopped;

    private void OnStateChanged()
    {
        switch (State)
        {
            case WaterfallState.Live:
                _receives = true;
                Quietly(() => SetCurrentValue(ScrollOffsetProperty, 0));
                break;
            case WaterfallState.Stopped:
                _receives = false;
                break;
            case WaterfallState.Review:
                if (ScrollOffset == 0) Rewind();
                break;
        }
        RunTimer();
        HistoryChanged?.Invoke();
    }

    private void RunTimer()
    {
        if (State != WaterfallState.Review || !IsLoaded) _timer.Stop();
        else if (!_timer.IsEnabled)
        {
            _credit = 0;
            _clock.Restart();
            _timer.Start();
        }
    }

    /// <summary>To where a review begins: with a full picture, if that leaves enough to play.</summary>
    private void Rewind()
    {
        int full = _count - LinesInView;
        Quietly(() => SetCurrentValue(ScrollOffsetProperty, full >= _count / 2 ? full : _count - 1));
        _credit = 0;
    }

    /// <summary>Plays the past for some seconds of the clock.</summary>
    internal void Advance(double seconds)
    {
        if (State != WaterfallState.Review) return;
        _credit += seconds * ReviewSpeed;
        int offset = ScrollOffset, steps = 0;
        for (; steps < offset; steps++)
        {
            // Pauses in what was received are cut short, and a recording that began again goes back in time.
            double wait = Math.Clamp((LineAt(offset - steps - 1)!.Time - LineAt(offset - steps)!.Time).TotalSeconds, 0, 1);
            if (_credit < wait) break;
            _credit -= wait;
        }
        if (steps > 0) Forward(steps);
        if (ScrollOffset > 0) return;
        if (ReviewLoop && _count > 1) Rewind();
        else SetCurrentValue(StateProperty, AtTheEnd);
    }

    private void Forward(int steps)
    {
        if (steps > LinesInView / 2)
        {
            Quietly(() => SetCurrentValue(ScrollOffsetProperty, ScrollOffset - steps));
            HistoryChanged?.Invoke();
            return;
        }
        for (; steps > 0; steps--)
        {
            HoldPicture = true;
            Quietly(() => SetCurrentValue(ScrollOffsetProperty, ScrollOffset - 1));
            HoldPicture = false;
            OnLineShown();
        }
        HistoryChanged?.Invoke();
    }

    /// <summary>Pauses, unless it is stopped, and goes some lines on, or back if below 0.</summary>
    public void Step(int lines)
    {
        if (State is WaterfallState.Live or WaterfallState.Review) SetCurrentValue(StateProperty, _receives ? WaterfallState.Paused : WaterfallState.Stopped);
        Quietly(() => ScrollTo((int)Math.Clamp((long)ScrollOffset - lines, 0, int.MaxValue)));
        HistoryChanged?.Invoke();
    }

    /// <summary>Goes to the newest line that is not after this time.</summary>
    public void ScrollToTime(DateTime time)
    {
        time = time.ToUniversalTime();
        int age = 0;
        while (age < _count - 1 && LineAt(age)!.Time > time) age++;
        ScrollTo(age);
    }

    /// <summary>Stretches time, or squeezes it below 1, and keeps a line at its place in the view. A live view stays live.</summary>
    /// <param name="part">Where the line is, from 0 at the newest side to 1.</param>
    private protected void ZoomTime(double factor, double part)
    {
        long serial = Serial - AgesOf((int)(part * RowsInView)).Newest;
        SetCurrentValue(TimeZoomProperty, Math.Clamp(TimeZoom * factor, 1 / MaxTimeZoom, MaxTimeZoom));
        if (ScrollOffset == 0) return;
        // At least one line back, or it would go live.
        ScrollTo((int)Math.Clamp(Serial - serial - (long)(part * RowsInView) * LinesPerRow, 1, int.MaxValue));
    }

    /// <summary>Stretches time, or squeezes it below 1, around the middle of the view. A live view stays live.</summary>
    public void ZoomTime(double factor)
    {
        if (!(factor > 0) || double.IsInfinity(factor)) throw new ArgumentOutOfRangeException(nameof(factor));
        ZoomTime(factor, 0.5);
    }

    /// <summary>How many times higher or lower time must be zoomed to show so many lines.</summary>
    private protected abstract double ZoomFor(int lines);

    /// <summary>Shows what was received between two times, as large as it goes.</summary>
    public void ShowTimeRange(DateTime from, DateTime to)
    {
        if (to < from) throw new ArgumentException("The range must end after its beginning.");
        (from, to) = (from.ToUniversalTime(), to.ToUniversalTime());
        int newest = 0;
        while (newest < _count - 1 && LineAt(newest)!.Time > to) newest++;
        int oldest = newest;
        while (oldest < _count - 1 && LineAt(oldest + 1)!.Time >= from) oldest++;
        SetCurrentValue(TimeZoomProperty, Math.Clamp(ZoomFor(oldest - newest + 1), 1 / MaxTimeZoom, MaxTimeZoom));
        ScrollTo(newest);
    }

    private protected void ScrollTo(int offset) => SetCurrentValue(ScrollOffsetProperty, Math.Clamp(offset, 0, Math.Max(0, _count - 1)));

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled) e.Handled = PressKey(e.Key, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        base.OnKeyDown(e);
    }

    internal virtual bool PressKey(Key key, bool control = false)
    {
        switch (key)
        {
            case Key.Add or Key.OemPlus when control: ZoomTime(1.5); break;
            case Key.Subtract or Key.OemMinus when control: ZoomTime(1 / 1.5); break;
            case Key.Home when control: SetCurrentValue(TimeZoomProperty, 1.0); break;
            case Key.Space: SetCurrentValue(StateProperty, State is WaterfallState.Live or WaterfallState.Review ? WaterfallState.Paused : WaterfallState.Live); break;
            case Key.R: SetCurrentValue(StateProperty, WaterfallState.Review); break;
            case Key.End: SetCurrentValue(StateProperty, WaterfallState.Live); break;
            case Key.PageUp: ScrollTo(ScrollOffset + Math.Max(1, LinesInView * 3 / 4)); break;
            case Key.PageDown: ScrollTo(ScrollOffset - Math.Max(1, LinesInView * 3 / 4)); break;
            case Key.Up: Step(-1); break;
            case Key.Down: Step(1); break;
            default: return false;
        }
        return true;
    }

    // ── What the colours tell ──

    private const int BackgroundLines = 48;

    private List<WaterfallLine> _reference = [];
    private float[]? _background;
    private (double Start, double Span, int Width, Detector Detector, bool Interpolate, WaterfallMode Mode, bool Flatten, object? Of) _backgroundFor;
    private long _backgroundAt;
    private float[] _projected = [];

    /// <summary>Keeps the lines in view as what <see cref="WaterfallMode.Difference"/> compares with.</summary>
    public void TakeReference()
    {
        int from = ScrollOffset;
        _reference = [.. Some(from, Math.Min(_count, from + Math.Max(1, LinesInView))).Select(l => l.Copy())];
        OnViewChanged();
        InvalidateVisual();
    }

    /// <summary>Lines evenly spread over a part of the past.</summary>
    private IEnumerable<WaterfallLine> Some(int from, int to)
    {
        int count = Math.Min(to - from, BackgroundLines);
        for (int n = 0; n < count; n++) yield return LineAt(from + (int)((long)n * (to - from) / count))!;
    }

    /// <summary>What is usual in each column, by some lines. Null if the mode needs none.</summary>
    private protected float[]? Usual(int width)
    {
        if (Mode is not (WaterfallMode.Changes or WaterfallMode.Difference)) return null;
        var now = (ViewStart, ViewSpan, width, Detector, Interpolate, Mode, Flattens, Mode == WaterfallMode.Difference ? (object)_reference : _lines);
        if (_background is not null && now == _backgroundFor && !IsBackgroundOld) return _background;

        var lines = (Mode == WaterfallMode.Difference ? _reference : Some(0, _count)).ToList();
        var columns = new float[lines.Count][];
        for (int n = 0; n < columns.Length; n++)
            lines[n].Project(ViewStart, ViewSpan, columns[n] = new float[width], Detector, Interpolate, BinAlignment == BinAlignment.Centered, Flattens, ref _projected);
        var background = new float[width];
        Span<float> values = stackalloc float[BackgroundLines];
        // A station that talks for two thirds of the time is still a change: only what is nearly always there is not.
        double part = Mode == WaterfallMode.Changes ? 0.2 : 0.5;
        for (int x = 0; x < width; x++)
        {
            int had = 0;
            foreach (var line in columns) if (!float.IsNegativeInfinity(line[x])) values[had++] = line[x];
            values[..had].Sort();
            background[x] = had == 0 ? float.NaN : values[(int)(had * part)];
        }
        (_background, _backgroundFor, _backgroundAt) = (background, now, Serial);
        return background;
    }

    /// <summary>What is usual changes slowly: now and then it is found anew, and all is coloured again.</summary>
    private protected bool IsBackgroundOld => Mode == WaterfallMode.Changes && Serial - _backgroundAt >= Math.Clamp(_count / 8, 4, 64);

    /// <summary>In dB, where a level of <see cref="WaterfallMode.Level"/> stands on the scale that means no difference.</summary>
    private protected double LevelZero => Mode switch
    {
        WaterfallMode.Level => 0,
        WaterfallMode.Difference => ReferenceLevel - LevelRange / 2,
        _ => ReferenceLevel - LevelRange,
    };

    /// <summary>Turns levels into what the mode shows, on the same scale. For any thread.</summary>
    private protected static void Relate(Span<float> columns, float floor, WaterfallMode mode, float zero, float[]? background)
    {
        if (mode == WaterfallMode.Level) return;
        for (int x = 0; x < columns.Length; x++)
        {
            float v = columns[x], usual = mode == WaterfallMode.AboveNoise ? floor : background is null ? float.NaN : background[x];
            if (!float.IsNegativeInfinity(v)) columns[x] = float.IsNaN(usual) ? float.NegativeInfinity : v - usual + zero;
        }
    }

    /// <summary>The level at a place for the readout, and how the mode sees it.</summary>
    private protected string LevelText(WaterfallLine line, double hz)
    {
        if (line.LevelAt(hz) is not { } level) return "";
        string text = level.ToString("0.0", CultureInfo.InvariantCulture) + " " + LevelUnit;
        double usual = double.NaN;
        if (Mode == WaterfallMode.AboveNoise) usual = line.Floor;
        else if (_background is { Length: > 0 } all && Mode != WaterfallMode.Level)
        {
            double part = (hz - ViewStart) / ViewSpan * all.Length;
            if (part >= 0 && part < all.Length) usual = all[(int)part];
        }
        if (Flattens) level -= line.UnevennessAt(hz);
        return double.IsNaN(usual) ? text : text + " (" + (level - usual).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " dB)";
    }

    // ── Drawing ──

    private protected override void DrawOver(DrawingContext dc, Rect plot)
    {
        if (!ShowState || State == WaterfallState.Live) return;
        string content = State switch
        {
            WaterfallState.Paused => "PAUSED",
            WaterfallState.Stopped => "STOPPED",
            _ => "REVIEW ×" + ReviewSpeed.ToString("0.##", CultureInfo.InvariantCulture),
        };
        if (ScrollOffset > 0 && LineAt(ScrollOffset) is { } line)
            content += "  -" + (LineAt(0)!.Time - line.Time).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        var text = Text(content, TuningBrush);
        double left = plot.Right - text.Width - 14;
        if (left < plot.Left) return;
        dc.DrawRoundedRectangle(ReadoutBackground, null, new(left, plot.Top + 4, text.Width + 10, text.Height + 4), 3, 3);
        dc.DrawText(text, new(left + 5, plot.Top + 6));
    }
}
