using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using RadioLibrary.Dsp;

namespace RadioLibrary;

/// <summary>Buttons for the mode, the width of the filter, the AGC, the squelch and what helps against noise of a <see cref="Receiver"/>.</summary>
/// <remarks>
/// Each mode keeps the filter and AGC it was left with. The tuning, the squelch, the pitch and the tools against noise stay the same in all modes.
/// </remarks>
public partial class ReceiverBar : UserControl
{
    // The brushes come first: the properties below use them as defaults, and statics initialise in order.
    private static readonly Brush DefaultAccent = RfDisplay.Solid(255, 255, 170, 70);
    private static readonly Brush DefaultButton = RfDisplay.Solid(255, 34, 39, 52);
    private static readonly Brush DefaultCheckedText = RfDisplay.Solid(255, 20, 16, 8);

    private static readonly DemodMode[] AllModes = Enum.GetValues<DemodMode>();

    private readonly Dictionary<DemodMode, ReceiverSettings> _left = [];
    private bool _updating;
    private double _squelch = double.NaN;

    static ReceiverBar() => FocusableProperty.OverrideMetadata(typeof(ReceiverBar), new FrameworkPropertyMetadata(false));

    public ReceiverBar()
    {
        InitializeComponent();
        foreach (var (name, decay) in AgcChoices)
            AgcButtons.Children.Add(Button(name, () => Change(double.IsNaN(decay) ? Settings with { Agc = false } : Settings with { Agc = true, AgcDecay = decay }), decay));
        ToneList.ItemsSource = new object[] { "Off" }.Concat(SubTone.Tones.Select(SubTone.Ctcss)).Concat(SubTone.Codes.Select(c => SubTone.Dcs(c)));
        ShowModes();
        Show();
    }

    private static readonly (string Name, double Decay)[] AgcChoices = [("Off", double.NaN), ("Fast", 100), ("Med", 500), ("Slow", 2000)];

    /// <summary>The user has changed something. <see cref="Settings"/> are the new ones.</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>The settings a mode starts with. Yours may have another de-emphasis, or other filters.</summary>
    public Func<DemodMode, ReceiverSettings> SettingsFor { get; set; } = ReceiverSettings.For;

    public static readonly DependencyProperty SettingsProperty = DependencyProperty.Register(nameof(Settings), typeof(ReceiverSettings), typeof(ReceiverBar),
        new FrameworkPropertyMetadata(new ReceiverSettings(), FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ReceiverBar)d).Show()), v => v is ReceiverSettings);
    /// <summary>What the receiver should do. Set it when something else has changed them, such as a filter dragged in a display.</summary>
    [Category("Data")] public ReceiverSettings Settings { get => (ReceiverSettings)GetValue(SettingsProperty); set => SetValue(SettingsProperty, value); }

    public static readonly DependencyProperty ModesProperty = DependencyProperty.Register(nameof(Modes), typeof(IEnumerable<DemodMode>), typeof(ReceiverBar),
        new PropertyMetadata(AllModes, (d, _) => ((ReceiverBar)d).ShowModes()));
    /// <summary>The modes that have a button. Null is all.</summary>
    [Category("Data")] public IEnumerable<DemodMode>? Modes { get => (IEnumerable<DemodMode>?)GetValue(ModesProperty); set => SetValue(ModesProperty, value); }

    public static readonly DependencyProperty SquelchMinimumProperty = DependencyProperty.Register(nameof(SquelchMinimum), typeof(double), typeof(ReceiverBar), new PropertyMetadata(-130.0, (d, _) => ((ReceiverBar)d).Show()));
    /// <summary>In dB, the left end of the slider.</summary>
    [Category("Data")] public double SquelchMinimum { get => (double)GetValue(SquelchMinimumProperty); set => SetValue(SquelchMinimumProperty, value); }

    public static readonly DependencyProperty SquelchMaximumProperty = DependencyProperty.Register(nameof(SquelchMaximum), typeof(double), typeof(ReceiverBar), new PropertyMetadata(0.0, (d, _) => ((ReceiverBar)d).Show()));
    /// <summary>In dB, the right end of the slider.</summary>
    [Category("Data")] public double SquelchMaximum { get => (double)GetValue(SquelchMaximumProperty); set => SetValue(SquelchMaximumProperty, value); }

    public static readonly DependencyProperty ShowAgcProperty = DependencyProperty.Register(nameof(ShowAgc), typeof(bool), typeof(ReceiverBar),
        new PropertyMetadata(true, (d, e) => ((ReceiverBar)d).AgcPart.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));
    [Category("Look")] public bool ShowAgc { get => (bool)GetValue(ShowAgcProperty); set => SetValue(ShowAgcProperty, value); }

    public static readonly DependencyProperty ShowSquelchProperty = DependencyProperty.Register(nameof(ShowSquelch), typeof(bool), typeof(ReceiverBar),
        new PropertyMetadata(true, (d, e) => ((ReceiverBar)d).SquelchPart.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));
    [Category("Look")] public bool ShowSquelch { get => (bool)GetValue(ShowSquelchProperty); set => SetValue(ShowSquelchProperty, value); }

    public static readonly DependencyProperty ShowNoiseToolsProperty = DependencyProperty.Register(nameof(ShowNoiseTools), typeof(bool), typeof(ReceiverBar),
        new PropertyMetadata(true, (d, e) => ((ReceiverBar)d).NoisePart.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));
    /// <summary>The noise blanker, the noise reduction and the automatic notch.</summary>
    [Category("Look")] public bool ShowNoiseTools { get => (bool)GetValue(ShowNoiseToolsProperty); set => SetValue(ShowNoiseToolsProperty, value); }

    public static readonly DependencyProperty ShowToneSquelchProperty = DependencyProperty.Register(nameof(ShowToneSquelch), typeof(bool), typeof(ReceiverBar),
        new PropertyMetadata(true, (d, _) => ((ReceiverBar)d).Show()));
    /// <summary>The list of CTCSS tones and DCS codes, which is there with NFM only.</summary>
    [Category("Look")] public bool ShowToneSquelch { get => (bool)GetValue(ShowToneSquelchProperty); set => SetValue(ShowToneSquelchProperty, value); }

    public static readonly DependencyProperty BlankerLevelProperty = DependencyProperty.Register(nameof(BlankerLevel), typeof(double), typeof(ReceiverBar), new PropertyMetadata(15.0), v => RfDisplay.Positive((double)v));
    /// <summary>What the button NB sets <see cref="ReceiverSettings.NoiseBlanker"/> to, in dB.</summary>
    [Category("Data")] public double BlankerLevel { get => (double)GetValue(BlankerLevelProperty); set => SetValue(BlankerLevelProperty, value); }

    public static readonly DependencyProperty ReductionStrengthProperty = DependencyProperty.Register(nameof(ReductionStrength), typeof(double), typeof(ReceiverBar), new PropertyMetadata(0.6), v => (double)v is > 0 and <= 1);
    /// <summary>What the button NR sets <see cref="ReceiverSettings.NoiseReduction"/> to, up to 1.</summary>
    [Category("Data")] public double ReductionStrength { get => (double)GetValue(ReductionStrengthProperty); set => SetValue(ReductionStrengthProperty, value); }

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(nameof(AccentBrush), typeof(Brush), typeof(ReceiverBar), new PropertyMetadata(DefaultAccent));
    /// <summary>The buttons that are chosen.</summary>
    [Category("Look")] public Brush? AccentBrush { get => (Brush?)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }

    public static readonly DependencyProperty ButtonBrushProperty = DependencyProperty.Register(nameof(ButtonBrush), typeof(Brush), typeof(ReceiverBar), new PropertyMetadata(DefaultButton));
    [Category("Look")] public Brush? ButtonBrush { get => (Brush?)GetValue(ButtonBrushProperty); set => SetValue(ButtonBrushProperty, value); }

    public static readonly DependencyProperty CheckedTextBrushProperty = DependencyProperty.Register(nameof(CheckedTextBrush), typeof(Brush), typeof(ReceiverBar), new PropertyMetadata(DefaultCheckedText));
    [Category("Look")] public Brush? CheckedTextBrush { get => (Brush?)GetValue(CheckedTextBrushProperty); set => SetValue(CheckedTextBrushProperty, value); }

    // ── Changes by the user ──

    private void Change(ReceiverSettings settings)
    {
        SetCurrentValue(SettingsProperty, settings);
        // The button was pressed, but may show something else now.
        Show();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>As the button of the mode does.</summary>
    public void ChooseMode(DemodMode mode)
    {
        var now = Settings;
        if (mode == now.Mode) { Show(); return; }
        _left[now.Mode] = now;
        var next = _left.TryGetValue(mode, out var left) ? left : SettingsFor(mode);
        Change(next.WithComfortOf(now) with { Offset = now.Offset });
    }

    /// <summary>The same mode with another width, in Hz.</summary>
    internal static ReceiverSettings WithWidth(ReceiverSettings s, double width)
    {
        var usual = ReceiverSettings.For(s.Mode);
        var (low, high) = s.Mode switch
        {
            DemodMode.Usb or DemodMode.Digu => (usual.FilterLow, usual.FilterLow + width),
            DemodMode.Lsb or DemodMode.Digl => (usual.FilterHigh - width, usual.FilterHigh),
            _ => (-width / 2, width / 2),
        };
        // The sound of a wide filter goes higher. That of FM depends on the station, and not on the filter.
        double cutoff = s.Mode switch
        {
            DemodMode.Am or DemodMode.Sam => Math.Max(width / 2, 2500),
            DemodMode.Dsb => Math.Max(usual.AudioCutoff, width / 2),
            DemodMode.Usb or DemodMode.Lsb or DemodMode.Digu or DemodMode.Digl => Math.Max(usual.AudioCutoff, Math.Max(-low, high) + 500),
            _ => s.AudioCutoff,
        };
        return s with { FilterLow = low, FilterHigh = high, AudioCutoff = cutoff };
    }

    private static double[] WidthsOf(DemodMode mode) => mode switch
    {
        DemodMode.Am or DemodMode.Sam => [5000, 6000, 8000, 10000, 15000],
        DemodMode.Dsb => [4000, 6000, 8000],
        DemodMode.Wfm => [150e3, 200e3, 250e3, 300e3],
        DemodMode.Usb or DemodMode.Lsb => [1800, 2200, 2600, 3000, 3600],
        DemodMode.Cw => [100, 250, 500, 1000],
        DemodMode.Digu or DemodMode.Digl => [2000, 3000, 4000, 6000],
        DemodMode.Raw => [10e3, 20e3, 40e3],
        _ => [8000, 12500, 16000, 25000],
    };

    private void OnSquelchButton(object sender, RoutedEventArgs e)
    {
        if (SquelchButton.IsChecked != true) Change(Settings with { Squelch = double.NaN });
        else Change(Settings with { Squelch = double.IsNaN(_squelch) ? SquelchSlider.Value : _squelch });
    }

    private void OnSquelchSlider(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsInitialized) return;
        _squelch = Math.Round(e.NewValue);
        if (double.IsNaN(Settings.Squelch)) SquelchText.Text = Db(_squelch);
        else Change(Settings with { Squelch = _squelch });
    }

    private void OnBlanker(object sender, RoutedEventArgs e) => Change(Settings with { NoiseBlanker = BlankerButton.IsChecked == true ? BlankerLevel : double.NaN });
    private void OnReduction(object sender, RoutedEventArgs e) => Change(Settings with { NoiseReduction = ReductionButton.IsChecked == true ? ReductionStrength : 0 });
    private void OnNotch(object sender, RoutedEventArgs e) => Change(Settings with { AutoNotch = NotchButton.IsChecked == true });

    private void OnTone(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && IsInitialized) Change(Settings with { ToneSquelch = ToneList.SelectedItem as SubTone });
    }

    // ── What is shown ──

    private ToggleButton Button(string text, Action click, object tag)
    {
        var button = new ToggleButton { Content = text, Tag = tag, Style = (Style)Resources["Choice"] };
        button.Click += (_, _) => click();
        return button;
    }

    private static string Label(DemodMode mode) => mode.ToString().ToUpperInvariant();
    private static string Db(double level) => string.Create(CultureInfo.InvariantCulture, $"{level:0} dB");
    internal static string Hz(double width) => width >= 1000 ? string.Create(CultureInfo.InvariantCulture, $"{width / 1000:0.##}k") : string.Create(CultureInfo.InvariantCulture, $"{width:0}");

    private void ShowModes()
    {
        ModeButtons.Children.Clear();
        foreach (var mode in (Modes ?? AllModes).Distinct()) ModeButtons.Children.Add(Button(Label(mode), () => ChooseMode(mode), mode));
        Show();
    }

    private void Show()
    {
        if (!IsInitialized) return;
        var s = Settings;
        double width = s.FilterHigh - s.FilterLow;
        foreach (ToggleButton b in ModeButtons.Children) b.IsChecked = (DemodMode)b.Tag == s.Mode;

        if (!Equals(WidthButtons.Tag, s.Mode))
        {
            WidthButtons.Tag = s.Mode;
            WidthButtons.Children.Clear();
            foreach (double w in WidthsOf(s.Mode)) WidthButtons.Children.Add(Button(Hz(w), () => Change(WithWidth(Settings, w)), w));
        }
        foreach (ToggleButton b in WidthButtons.Children)
        {
            var preset = WithWidth(s, (double)b.Tag);
            // One dragged to nearly the same place is the same.
            double near = Math.Max(1, width * 0.005);
            b.IsChecked = Math.Abs(preset.FilterLow - s.FilterLow) <= near && Math.Abs(preset.FilterHigh - s.FilterHigh) <= near;
        }
        Width_.Text = $"Filter {Hz(width)}Hz".Replace("kHz", " kHz");
        if (width < 1000) Width_.Text = $"Filter {width:0} Hz";

        // The others have a volume of their own.
        AgcButtons.IsEnabled = s.Mode is DemodMode.Usb or DemodMode.Lsb or DemodMode.Cw or DemodMode.Dsb or DemodMode.Digu or DemodMode.Digl;
        double nearest = AgcChoices.Skip(1).MinBy(c => Math.Abs(Math.Log(c.Decay / s.AgcDecay))).Decay;
        foreach (ToggleButton b in AgcButtons.Children) b.IsChecked = AgcButtons.IsEnabled && (s.Agc ? (double)b.Tag == nearest : double.IsNaN((double)b.Tag));

        BlankerButton.IsChecked = !double.IsNaN(s.NoiseBlanker);
        ReductionButton.IsChecked = s.NoiseReduction > 0;
        NotchButton.IsChecked = s.AutoNotch;
        // Data must come through as it is.
        ReductionButton.IsEnabled = s.Mode is not (DemodMode.Digu or DemodMode.Digl or DemodMode.Raw);
        NotchButton.IsEnabled = ReductionButton.IsEnabled && s.Mode != DemodMode.Cw;
        TonePart.Visibility = ShowToneSquelch && s.Mode == DemodMode.Nfm ? Visibility.Visible : Visibility.Collapsed;

        _updating = true;
        ToneList.SelectedItem = (object?)s.ToneSquelch ?? "Off";
        bool squelched = !double.IsNaN(s.Squelch);
        SquelchButton.IsChecked = squelched;
        if (squelched) _squelch = s.Squelch;
        // Not the bindings: they come too late for the value.
        (SquelchSlider.Minimum, SquelchSlider.Maximum) = (SquelchMinimum, SquelchMaximum);
        SquelchSlider.Value = double.IsNaN(_squelch) ? (SquelchMinimum + SquelchMaximum) / 2 : _squelch;
        SquelchText.Text = Db(squelched ? s.Squelch : SquelchSlider.Value);
        _updating = false;
    }
}
