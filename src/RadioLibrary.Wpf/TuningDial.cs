using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioLibrary;

/// <summary>One of the two frequencies a <see cref="TuningDial"/> keeps.</summary>
public enum Vfo { A, B }

/// <summary>
/// The frequency in large digits. The wheel or a click changes the digit under the mouse, typed digits set a new frequency,
/// and a second frequency waits below.
/// </summary>
/// <remarks>
/// Bind <see cref="Frequency"/> to <see cref="RfDisplay.TunedFrequency"/>. The limits and the lock hold back the user, not the
/// program: a radio that is turned by hand always shows.
/// </remarks>
public class TuningDial : Control
{
    // The brushes come first: the properties below use them as defaults, and statics initialise in order.
    private static readonly Brush DefaultAccent = RfDisplay.Solid(255, 255, 170, 70);
    private static readonly Brush DefaultText = RfDisplay.Solid(255, 230, 236, 245);
    private static readonly Brush DefaultDim = RfDisplay.Solid(255, 78, 86, 104);

    private const double SmallPart = 0.42;      // of the size of the digits, for all but the digits

    private int _hover = -1, _selected = -1;    // digits, counted from the one for 1 Hz
    private string? _entry;
    private bool _syncing;
    private int _wheel;

    static TuningDial()
    {
        FocusableProperty.OverrideMetadata(typeof(TuningDial), new FrameworkPropertyMetadata(true));
        FocusVisualStyleProperty.OverrideMetadata(typeof(TuningDial), new FrameworkPropertyMetadata(null));
        ClipToBoundsProperty.OverrideMetadata(typeof(TuningDial), new PropertyMetadata(true));
        BackgroundProperty.OverrideMetadata(typeof(TuningDial), new FrameworkPropertyMetadata(RfDisplay.Solid(255, 13, 15, 22), FrameworkPropertyMetadataOptions.AffectsRender));
        PaddingProperty.OverrideMetadata(typeof(TuningDial), new FrameworkPropertyMetadata(new Thickness(10, 4, 10, 6), FrameworkPropertyMetadataOptions.AffectsMeasure));
        FontFamilyProperty.OverrideMetadata(typeof(TuningDial), new FrameworkPropertyMetadata(new FontFamily("Consolas")));
    }

    /// <summary>The user or the program has chosen the other frequency. Its mode and filter are for the program to keep.</summary>
    public event EventHandler? ActiveVfoChanged;

    private static DependencyProperty Register<T>(string name, T value, bool twoWay = false, bool measure = false,
        Predicate<T>? valid = null, Action<TuningDial>? changed = null)
    {
        var flags = measure ? FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender : FrameworkPropertyMetadataOptions.AffectsRender;
        if (twoWay) flags |= FrameworkPropertyMetadataOptions.BindsTwoWayByDefault;
        return DependencyProperty.Register(name, typeof(T), typeof(TuningDial),
            new FrameworkPropertyMetadata(value, flags, (d, _) => changed?.Invoke((TuningDial)d)), valid is null ? null : v => valid((T)v));
    }

    // ── Tuning ──

    public static readonly DependencyProperty FrequencyProperty = Register(nameof(Frequency), double.NaN, twoWay: true, valid: RfDisplay.FiniteOrNaN, changed: d => d.OnFrequency());
    /// <summary>In Hz, the one that is tuned: that of <see cref="ActiveVfo"/>. NaN shows dashes.</summary>
    [Category("Tuning")] public double Frequency { get => (double)GetValue(FrequencyProperty); set => SetValue(FrequencyProperty, value); }

    public static readonly DependencyProperty FrequencyAProperty = Register(nameof(FrequencyA), double.NaN, twoWay: true, valid: RfDisplay.FiniteOrNaN, changed: d => d.OnVfo(Vfo.A));
    [Category("Tuning")] public double FrequencyA { get => (double)GetValue(FrequencyAProperty); set => SetValue(FrequencyAProperty, value); }

    public static readonly DependencyProperty FrequencyBProperty = Register(nameof(FrequencyB), double.NaN, twoWay: true, valid: RfDisplay.FiniteOrNaN, changed: d => d.OnVfo(Vfo.B));
    [Category("Tuning")] public double FrequencyB { get => (double)GetValue(FrequencyBProperty); set => SetValue(FrequencyBProperty, value); }

    public static readonly DependencyProperty ActiveVfoProperty = Register(nameof(ActiveVfo), Vfo.A, twoWay: true, valid: v => v is Vfo.A or Vfo.B, changed: d => d.OnActiveVfo());
    [Category("Tuning")] public Vfo ActiveVfo { get => (Vfo)GetValue(ActiveVfoProperty); set => SetValue(ActiveVfoProperty, value); }

    public static readonly DependencyProperty TuningStepProperty = Register(nameof(TuningStep), 0.0, valid: RfDisplay.NotNegative);
    /// <summary>In Hz, for the wheel beside the digits and the Page keys, which land on multiples of it. 0 leaves those without effect.</summary>
    [Category("Tuning")] public double TuningStep { get => (double)GetValue(TuningStepProperty); set => SetValue(TuningStepProperty, value); }

    public static readonly DependencyProperty MinimumFrequencyProperty = Register(nameof(MinimumFrequency), 0.0, valid: RfDisplay.Finite);
    /// <summary>In Hz, the lowest the user can tune to.</summary>
    [Category("Tuning")] public double MinimumFrequency { get => (double)GetValue(MinimumFrequencyProperty); set => SetValue(MinimumFrequencyProperty, value); }

    public static readonly DependencyProperty MaximumFrequencyProperty = Register(nameof(MaximumFrequency), double.PositiveInfinity, valid: v => !double.IsNaN(v));
    /// <summary>In Hz, the highest the user can tune to. The number of <see cref="Digits"/> is a limit too.</summary>
    [Category("Tuning")] public double MaximumFrequency { get => (double)GetValue(MaximumFrequencyProperty); set => SetValue(MaximumFrequencyProperty, value); }

    public static readonly DependencyProperty FrequencyOffsetProperty = Register(nameof(FrequencyOffset), 0.0, valid: RfDisplay.Finite);
    /// <summary>In Hz, added to what is shown: the LNB or transverter in front of the radio.</summary>
    [Category("Tuning")] public double FrequencyOffset { get => (double)GetValue(FrequencyOffsetProperty); set => SetValue(FrequencyOffsetProperty, value); }

    public static readonly DependencyProperty IsLockedProperty = Register(nameof(IsLocked), false, twoWay: true, changed: d => d._entry = null);
    /// <summary>Keeps the user from tuning by accident.</summary>
    [Category("Tuning")] public bool IsLocked { get => (bool)GetValue(IsLockedProperty); set => SetValue(IsLockedProperty, value); }

    // ── Look ──

    public static readonly DependencyProperty DigitsProperty = Register(nameof(Digits), 10, measure: true, valid: v => v is >= 4 and <= 12);
    /// <summary>How many digits there are, down to 1 Hz: 10 reach to 9.999 GHz.</summary>
    [Category("Look")] public int Digits { get => (int)GetValue(DigitsProperty); set => SetValue(DigitsProperty, value); }

    public static readonly DependencyProperty DigitSizeProperty = Register(nameof(DigitSize), 40.0, measure: true, valid: RfDisplay.Positive);
    /// <summary>The font size of the digits. The rest follows it.</summary>
    [Category("Look")] public double DigitSize { get => (double)GetValue(DigitSizeProperty); set => SetValue(DigitSizeProperty, value); }

    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush), DefaultText);
    [Category("Look")] public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    public static readonly DependencyProperty ShowVfosProperty = Register(nameof(ShowVfos), true, measure: true);
    /// <summary>Shows the other frequency below, and the buttons that swap and copy.</summary>
    [Category("Look")] public bool ShowVfos { get => (bool)GetValue(ShowVfosProperty); set => SetValue(ShowVfosProperty, value); }

    public static readonly DependencyProperty AccentBrushProperty = Register<Brush?>(nameof(AccentBrush), DefaultAccent);
    /// <summary>The digit under the mouse, and what is being typed.</summary>
    [Category("Look")] public Brush? AccentBrush { get => (Brush?)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }

    public static readonly DependencyProperty DimBrushProperty = Register<Brush?>(nameof(DimBrush), DefaultDim);
    /// <summary>Leading zeros and labels.</summary>
    [Category("Look")] public Brush? DimBrush { get => (Brush?)GetValue(DimBrushProperty); set => SetValue(DimBrushProperty, value); }

    // ── VFOs ──

    private DependencyProperty PropertyOf(Vfo vfo) => vfo == Vfo.A ? FrequencyAProperty : FrequencyBProperty;
    private double OtherFrequency => ActiveVfo == Vfo.A ? FrequencyB : FrequencyA;

    private void Sync(Action set)
    {
        if (_syncing) return;
        _syncing = true;
        try { set(); }
        finally { _syncing = false; }
    }

    private void OnFrequency() => Sync(() => SetCurrentValue(PropertyOf(ActiveVfo), Frequency));

    private void OnVfo(Vfo vfo)
    {
        if (vfo == ActiveVfo) Sync(() => SetCurrentValue(FrequencyProperty, GetValue(PropertyOf(vfo))));
    }

    private void OnActiveVfo()
    {
        _entry = null;
        // One that was never set starts where the other is.
        Sync(() =>
        {
            var property = PropertyOf(ActiveVfo);
            if (double.IsNaN((double)GetValue(property))) SetCurrentValue(property, Frequency);
            SetCurrentValue(FrequencyProperty, GetValue(property));
        });
        ActiveVfoChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Goes to the other frequency.</summary>
    public void SwitchVfo() => SetCurrentValue(ActiveVfoProperty, ActiveVfo == Vfo.A ? Vfo.B : Vfo.A);

    /// <summary>Makes the other frequency the same as this one.</summary>
    public void CopyVfo() => SetCurrentValue(PropertyOf(ActiveVfo == Vfo.A ? Vfo.B : Vfo.A), Frequency);

    // ── Tuning by the user ──

    private double Shown => Math.Round(Frequency + FrequencyOffset);
    private double Highest => Math.Pow(10, Digits) - 1;

    private void Tune(double shown)
    {
        if (IsLocked || !double.IsFinite(shown)) return;
        double hz = Math.Clamp(shown, 0, Highest) - FrequencyOffset;
        double maximum = Math.Max(MinimumFrequency, MaximumFrequency);
        SetCurrentValue(FrequencyProperty, Math.Clamp(hz, MinimumFrequency, maximum));
    }

    /// <summary>Turns one digit, and those before it along with it.</summary>
    /// <param name="digit">0 for 1 Hz, 3 for 1 kHz.</param>
    internal void Turn(int digit, int by)
    {
        if (double.IsNaN(Frequency)) return;
        double next = Shown + by * Math.Pow(10, digit);
        // Not to the end of the range: the digits to the right would be lost.
        if (next >= 0 && next <= Highest) Tune(next);
    }

    /// <summary>Moves by steps of <see cref="TuningStep"/>, first to a multiple of it.</summary>
    public void Step(int steps)
    {
        double step = TuningStep;
        if (step <= 0 || steps == 0 || double.IsNaN(Frequency)) return;
        // Not what is shown: a step may be a part of 1 Hz, or 8333.33.
        double at = (Frequency + FrequencyOffset) / step, near = Math.Round(at);
        // A hair beside a multiple counts as on it.
        if (Math.Abs(at - near) > 1e-6) near = steps > 0 ? Math.Floor(at) : Math.Ceiling(at);
        Tune((near + steps) * step);
    }

    /// <summary>
    /// Reads what a user may type: MHz, or with k, M, G or H for Hz behind it. NaN if it is no frequency.
    /// </summary>
    internal static double Parse(string text)
    {
        text = text.Trim().Replace(',', '.');
        if (text.EndsWith("Hz", StringComparison.OrdinalIgnoreCase) && text.Length > 2 && char.IsLetter(text[^3])) text = text[..^2];
        else if (text.EndsWith("Hz", StringComparison.OrdinalIgnoreCase)) text = text[..^1];
        double unit = 1e6;
        if (text.Length > 0 && char.IsLetter(text[^1]))
        {
            unit = char.ToUpperInvariant(text[^1]) switch { 'H' => 1, 'K' => 1e3, 'M' => 1e6, 'G' => 1e9, _ => double.NaN };
            text = text[..^1].TrimEnd();
        }
        // 14.074.000, as it is shown
        int dots = text.Count(c => c == '.');
        if (dots > 1)
        {
            int first = text.IndexOf('.');
            text = string.Concat(text.AsSpan(0, first + 1), text[(first + 1)..].Replace(".", ""));
        }
        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) ? value * unit : double.NaN;
    }

    // ── Layout ──

    private FormattedText Text(string text, double size, Brush? brush) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), size, brush ?? Brushes.Transparent, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private double SmallSize => Math.Max(9, DigitSize * SmallPart);
    private double DigitWidth => Text("0", DigitSize, null).WidthIncludingTrailingWhitespace;
    private double DotWidth => Text("0", DigitSize, null).WidthIncludingTrailingWhitespace * 0.5;
    private double DigitHeight => Text("0", DigitSize, null).Height;
    private double DigitsWidth => Digits * DigitWidth + (Digits - 1) / 3 * DotWidth;
    private double LeftOfDigits => Padding.Left + (ShowVfos ? Text("A ", SmallSize, null).WidthIncludingTrailingWhitespace : 0);

    protected override Size MeasureOverride(Size constraint)
    {
        double small = Text("0", SmallSize, null).Height;
        double width = LeftOfDigits + DigitsWidth + Text(" MHz", SmallSize, null).WidthIncludingTrailingWhitespace + Padding.Right;
        double height = Padding.Top + DigitHeight + (ShowVfos ? small : 0) + Padding.Bottom;
        return new(Math.Min(width, constraint.Width), Math.Min(height, constraint.Height));
    }

    /// <summary>Where a digit is, counted from the one for 1 Hz.</summary>
    internal Rect DigitRect(int digit)
    {
        int fromLeft = Digits - 1 - digit;
        // A dot stands after each digit that has a multiple of three behind it.
        int dots = (Digits - 1) / 3 - digit / 3;
        return new(LeftOfDigits + fromLeft * DigitWidth + dots * DotWidth, Padding.Top, DigitWidth, DigitHeight);
    }

    private int DigitAt(Point p)
    {
        for (int i = 0; i < Digits; i++) if (DigitRect(i).Contains(p)) return i;
        return -1;
    }

    private enum Part { None, Other, Swap, Copy, Lock }

    /// <summary>The line below the digits: the other frequency, and what can be clicked.</summary>
    private IEnumerable<(Part Part, FormattedText Text, Rect Rect)> Below()
    {
        if (!ShowVfos) yield break;
        double x = Padding.Left, y = Padding.Top + DigitHeight;
        var other = ActiveVfo == Vfo.A ? Vfo.B : Vfo.A;
        (Part, string, Brush?)[] parts =
        [
            (Part.Other, $"{other} {Format(OtherFrequency + FrequencyOffset)}", TextBrush), (Part.Swap, "A/B", AccentBrush), (Part.Copy, "A=B", AccentBrush),
            (Part.Lock, IsLocked ? "LOCKED" : "LOCK", IsLocked ? AccentBrush : DimBrush),
        ];
        foreach (var (part, text, brush) in parts)
        {
            var formatted = Text(text, SmallSize, brush);
            yield return (part, formatted, new(x, y, formatted.WidthIncludingTrailingWhitespace, formatted.Height));
            x += formatted.WidthIncludingTrailingWhitespace + SmallSize;
        }
    }

    /// <summary>14.074.000, with dots between the thousands.</summary>
    internal static string Format(double hz) => double.IsNaN(hz) ? "---" : Math.Round(hz).ToString("#,0", Dotted);

    private static readonly NumberFormatInfo Dotted = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new(RenderSize));
        var bright = IsLocked ? DimBrush : TextBrush;
        if (ShowVfos) Small(ActiveVfo.ToString(), Padding.Left, AccentBrush);
        Small(_entry is null ? "MHz" : Unit(_entry), LeftOfDigits + DigitsWidth + SmallSize * 0.4, DimBrush);

        if (_entry is not null)
        {
            var typed = Text(_entry + "_", DigitSize, AccentBrush);
            dc.DrawText(typed, new(Math.Max(LeftOfDigits, LeftOfDigits + DigitsWidth - typed.WidthIncludingTrailingWhitespace), Padding.Top));
        }
        else
        {
            double shown = Shown;
            bool fits = shown >= 0 && shown <= Highest;
            string digits = fits ? shown.ToString("0", CultureInfo.InvariantCulture).PadLeft(Digits, '0') : new('-', Digits);
            int marked = IsLocked || !fits ? -1 : _hover >= 0 ? _hover : IsKeyboardFocused ? _selected : -1;
            for (int i = 0; i < Digits; i++)
            {
                var rect = DigitRect(i);
                // Up to 1 MHz a leading zero says something.
                bool leading = !fits || i > 6 && shown < Math.Pow(10, i);
                if (i == marked) dc.DrawRectangle(AccentBrush, null, new(rect.Left, rect.Bottom - 3, rect.Width, 2));
                dc.DrawText(Text(digits[Digits - 1 - i].ToString(), DigitSize, i == marked ? AccentBrush : leading ? DimBrush : bright), rect.TopLeft);
                if (i % 3 == 0 && i > 0)
                {
                    var dot = Text(".", DigitSize, leading ? DimBrush : bright);
                    dc.DrawText(dot, new(rect.Right + (DotWidth - dot.WidthIncludingTrailingWhitespace) / 2, rect.Top));
                }
            }
        }
        foreach (var (_, text, rect) in Below()) dc.DrawText(text, rect.TopLeft);

        void Small(string text, double x, Brush? brush)
        {
            var formatted = Text(text, SmallSize, brush);
            dc.DrawText(formatted, new(x, Padding.Top + Text("0", DigitSize, null).Baseline - formatted.Baseline));
        }
    }

    private static string Unit(string entry) => entry.Length > 0 && char.IsLetter(entry[^1]) ? "" : "MHz";

    // ── Mouse ──

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Hover(DigitAt(e.GetPosition(this)));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Hover(-1);
    }

    private void Hover(int digit)
    {
        if (digit == _hover) return;
        _hover = digit;
        _wheel = 0;
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.ChangedButton is MouseButton.Left or MouseButton.Right) e.Handled = Press(e.GetPosition(this), e.ChangedButton == MouseButton.Right);
    }

    /// <summary>A click: above the middle of a digit up, below it down, and with the right button zeros from there on.</summary>
    internal bool Press(Point p, bool right)
    {
        if (DigitAt(p) is >= 0 and var digit)
        {
            _entry = null;
            _selected = digit;
            var rect = DigitRect(digit);
            if (!right) Turn(digit, p.Y < rect.Top + rect.Height / 2 ? 1 : -1);
            else if (!double.IsNaN(Frequency)) Tune(Math.Floor(Shown / Math.Pow(10, digit + 1)) * Math.Pow(10, digit + 1));
            InvalidateVisual();
            return true;
        }
        if (right) return false;
        var part = Below().FirstOrDefault(b => b.Rect.Contains(p)).Part;
        switch (part)
        {
            case Part.Lock: SetCurrentValue(IsLockedProperty, !IsLocked); return true;
            case Part.None: return false;
        }
        // The lock is for these too: they retune, or lose a frequency.
        if (IsLocked) return true;
        if (part == Part.Copy) CopyVfo(); else SwitchVfo();
        return true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        // Touch pads send parts of a notch.
        _wheel += e.Delta;
        int notches = _wheel / Mouse.MouseWheelDeltaForOneLine;
        _wheel -= notches * Mouse.MouseWheelDeltaForOneLine;
        int digit = DigitAt(e.GetPosition(this));
        _entry = null;
        if (digit >= 0) Turn(digit, notches);
        else Step(notches);
        e.Handled = true;
    }

    // ── Keys ──

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _entry = null;
        InvalidateVisual();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (_selected < 0 || _selected >= Digits) _selected = 3;
        InvalidateVisual();
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (!e.Handled) e.Handled = Type(e.Text);
    }

    /// <summary>Takes a typed character, if it can be a part of a frequency.</summary>
    internal bool Type(string text)
    {
        if (IsLocked || text.Length != 1) return false;
        char c = text[0] == ',' ? '.' : char.ToLowerInvariant(text[0]);
        if (!char.IsAsciiDigit(c) && c != '.' && !(_entry is { Length: > 0 } && c is 'k' or 'm' or 'g' or 'h')) return false;
        if ((_entry?.Length ?? 0) > Digits + 3) return true;
        _entry += c;
        // The unit is the end of it.
        if (char.IsLetter(c)) Enter();
        InvalidateVisual();
        return true;
    }

    private void Enter()
    {
        double hz = Parse(_entry ?? "");
        _entry = null;
        // Never to another frequency than the one typed.
        if (hz >= 0 && hz <= Highest && hz - FrequencyOffset >= MinimumFrequency && hz - FrequencyOffset <= MaximumFrequency) Tune(hz);
        else if (!double.IsNaN(hz)) System.Media.SystemSounds.Beep.Play();
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled) e.Handled = Press(e.Key);
    }

    internal bool Press(Key key)
    {
        switch (key)
        {
            case Key.Enter when _entry is not null: Enter(); break;
            case Key.Escape when _entry is not null: _entry = null; break;
            case Key.Back when _entry is not null: _entry = _entry.Length > 1 ? _entry[..^1] : null; break;
            case Key.Left: _entry = null; _selected = Math.Min(Digits - 1, _selected + 1); break;
            case Key.Right: _entry = null; _selected = Math.Max(0, _selected - 1); break;
            case Key.Up or Key.Down: _entry = null; if (_selected >= 0) Turn(_selected, key == Key.Up ? 1 : -1); break;
            case Key.PageUp: _entry = null; Step(1); break;
            case Key.PageDown: _entry = null; Step(-1); break;
            default: return false;
        }
        InvalidateVisual();
        return true;
    }
}
