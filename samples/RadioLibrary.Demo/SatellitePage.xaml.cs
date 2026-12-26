using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using RadioLibrary.Radio;
using RadioLibrary.Satellites;

namespace RadioLibrary.Demo;

/// <summary>Where satellites are and when they pass, and a rotator that follows them.</summary>
public partial class SatellitePage : UserControl
{
    private const string Address = "https://celestrak.org/NORAD/elements/gp.php?GROUP=amateur&FORMAT=json";

    /// <param name="Pass">What the row is about.</param>
    private sealed record Row(Pass Pass)
    {
        public string Rise => Pass.Rise.Time.ToLocalTime().ToString("ddd d MMM  HH:mm:ss", CultureInfo.CurrentCulture);
        public string From => $"{Pass.Rise.Azimuth:0}°";
        public string Top => $"{Pass.Top.Time.ToLocalTime():HH:mm:ss}";
        public string High => $"{Pass.MaxElevation:0}°";
        public string Set => $"{Pass.Set.Time.ToLocalTime():HH:mm:ss}";
        public string To => $"{Pass.Set.Azimuth:0}°";
        public string Lasts => $"{Pass.Duration:mm\\:ss}";
    }

    private Place _place = Place.FromLocator("JO22nf");
    private RotctldControl? _rotator;
    private RotatorPlan? _plan;
    private Pass? _pass;
    private bool _asking;
    private (double Azimuth, double Elevation) _sent = (double.NaN, double.NaN);

    /// <summary>What time it is. Another one for pictures.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public SatellitePage()
    {
        InitializeComponent();
        Locator.Text = _place.Locator;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += async (_, _) => { ShowNow(); await Turn(); };
        Loaded += (_, _) => timer.Start();
        // Nothing turns that nobody looks at.
        Unloaded += (_, _) => { timer.Stop(); FollowBox.IsChecked = false; };
        Dispatcher.ShutdownStarted += (_, _) => _rotator?.Dispose();
        ShowExamples();
    }

    /// <summary>Orbits like those of real ones, but not the real ones: those have to be fetched.</summary>
    public void ShowExamples()
    {
        var today = Clock().Date;
        Show([
            Satellite.FromElements("Example: space station", today, 51.64, 110, 0.0006, 60, 40, 15.5, 1e-4),
            Satellite.FromElements("Example: over the poles", today, 98.2, 200, 0.001, 90, 100, 14.6, 2e-5),
            Satellite.FromElements("Example: high and long", today, 63, 80, 0.6, 270, 0, 3),
        ]);
        Status.Text = "These are examples. Fetch or open the elements of real satellites.";
    }

    private void Show(IReadOnlyList<Satellite> satellites)
    {
        Satellites.ItemsSource = satellites;
        Satellites.SelectedIndex = 0;
        double age = (Clock() - satellites[0].Epoch).TotalDays;
        Status.Text = $"{satellites.Count} satellites" + (age > 14 ? $". The elements are {age:0} days old: fetch new ones." : "");
    }

    // ── Elements ──

    private async void OnFetch(object sender, RoutedEventArgs e)
    {
        Fetch.IsEnabled = false;
        Status.Text = "Fetching…";
        try
        {
            // They ask to do this no more than once in two hours.
            string file = Path.Combine(Path.GetTempPath(), "radiolibrary-amateur-satellites.json");
            if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromHours(2))
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                string text = await client.GetStringAsync(Address);
                Show(Satellite.Parse(text));
                await File.WriteAllTextAsync(file, text);
            }
            else Show(Satellite.Parse(await File.ReadAllTextAsync(file)));
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or FormatException or IOException or UnauthorizedAccessException) { Status.Text = x.Message; }
        Fetch.IsEnabled = true;
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Open orbital elements", Filter = "Elements|*.tle;*.txt;*.json|All|*.*" };
        if (dialog.ShowDialog() != true) return;
        try { Show(Satellite.Parse(File.ReadAllText(dialog.FileName))); }
        catch (Exception x) when (x is FormatException or IOException or UnauthorizedAccessException) { Status.Text = x.Message; }
    }

    private void OnPaste(object sender, RoutedEventArgs e)
    {
        try { Show(Satellite.Parse(Clipboard.GetText())); }
        catch (Exception x) when (x is FormatException or System.Runtime.InteropServices.COMException) { Status.Text = x.Message; }
    }

    // ── Passes ──

    private void OnLocator(object sender, TextChangedEventArgs e)
    {
        try { _place = Place.FromLocator(Locator.Text); }
        catch (FormatException) { return; }
        if (Satellites.SelectedItem is not null) OnSatellite(this, null);
    }

    private void OnSatellite(object sender, SelectionChangedEventArgs? e)
    {
        if (Satellites.SelectedItem is not Satellite satellite) return;
        // It would swing over to the other one.
        FollowBox.IsChecked = false;
        List.ItemsSource = satellite.Passes(_place, Clock().AddMinutes(-20), TimeSpan.FromDays(2), 3).Where(p => p.Set.Time > Clock()).Select(p => new Row(p)).ToArray();
        (_pass, _plan, Sky.Track) = (null, null, null);
        List.SelectedIndex = 0;
        ShowNow();
    }

    /// <summary>The first pass that comes as high as this, at its middle.</summary>
    internal void JumpTo(double elevation)
    {
        var row = List.Items.OfType<Row>().First(r => r.Pass.MaxElevation >= elevation);
        List.SelectedItem = row;
        var time = row.Pass.Rise.Time + row.Pass.Duration * 0.35;
        Clock = () => time;
        ShowNow();
    }

    private void OnPass(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is not Row { Pass: var pass } || Satellites.SelectedItem is not Satellite satellite) return;
        var track = satellite.Track(_place, pass, 120);
        _pass = pass;
        _plan = RotatorPlan.For(track);
        Sky.Track = track.Select((l, n) => new SkyPoint(l.Azimuth, l.Elevation, n is 0 or 60 or 119 ? $"{l.Time.ToLocalTime():HH:mm}" : "")).ToArray();
    }

    private void ShowNow()
    {
        if (Satellites.SelectedItem is not Satellite satellite) return;
        var now = Clock();
        try
        {
            var look = satellite.LookFrom(_place, now);
            var below = satellite.Below(now);
            Sky.Points = [new(look.Azimuth, look.Elevation, satellite.Name)];
            string tuned = double.TryParse(Downlink.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double mhz) && mhz > 0
                ? $"\nReceive on {look.Receive(mhz * 1e6) / 1e6:0.00000} MHz, {look.Receive(mhz * 1e6) - mhz * 1e6:+0;-0} Hz by its speed" : "";
            Now.Text = $"{(look.IsUp ? "Up" : "Below the horizon")}: azimuth {look.Azimuth:0.0}°, elevation {look.Elevation:0.0}°, {look.Range:0} km away\n"
                + $"Above {below.Locator}, {below.Altitude / 1000:0} km high" + tuned;
        }
        catch (InvalidOperationException e) { (Now.Text, Sky.Points) = (e.Message, null); }
        // The next one is on when this is over.
        if (_pass is not null && _pass.Set.Time < now && List.Items.OfType<Row>().FirstOrDefault(r => r.Pass.Set.Time > now) is { } next) List.SelectedItem = next;
    }

    // ── Rotator ──

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (_rotator is not null) { Disconnect(""); return; }
        var parts = Host.Text.Trim().Split(':');
        int port = 4533;
        if (parts.Length > 2 || parts[0] == "" || parts.Length == 2 && !int.TryParse(parts[1], out port) || port is < 1 or > 65535) { RotatorText.Text = "Write it as address:port."; return; }
        Connect.IsEnabled = false;
        var rotator = new RotctldControl(parts[0], port);
        try
        {
            await rotator.ConnectAsync();
            _rotator = rotator;
            (Connect.Content, FollowBox.IsEnabled, Halt.IsEnabled) = ("Disconnect", true, true);
        }
        catch (RadioException x) { rotator.Dispose(); RotatorText.Text = x.Message; }
        Connect.IsEnabled = true;
    }

    private void Disconnect(string why)
    {
        _rotator?.Dispose();
        _rotator = null;
        (Connect.Content, FollowBox.IsEnabled, FollowBox.IsChecked, Halt.IsEnabled, RotatorText.Text, Sky.RotatorAzimuth) = ("Connect", false, false, false, why, double.NaN);
    }

    private async void OnHalt(object sender, RoutedEventArgs e)
    {
        FollowBox.IsChecked = false;
        try { if (_rotator is { } rotator) await rotator.StopAsync(); }
        catch (RadioRefusedException x) { RotatorText.Text = x.Message; }
        catch (RadioException x) { Disconnect(x.Message); }
    }

    private async Task Turn()
    {
        if (_rotator is not { } rotator || _asking) return;
        _asking = true;
        try
        {
            var (azimuth, elevation) = await rotator.GetPositionAsync();
            if (_rotator != rotator) return;
            (Sky.RotatorAzimuth, Sky.RotatorElevation) = (azimuth, elevation);
            RotatorText.Text = $"At {azimuth:0}°, {elevation:0}°";
            if (FollowBox.IsChecked != true) { _sent = (double.NaN, double.NaN); return; }
            if (_plan is not { } plan || _pass is not { } pass || Satellites.SelectedItem is not Satellite satellite) return;
            // Two minutes before, it goes to where the satellite will rise.
            var now = Clock();
            if (now < pass.Rise.Time.AddMinutes(-2) || now > pass.Set.Time) return;
            var to = plan.Point(now < pass.Rise.Time ? pass.Rise : satellite.LookFrom(_place, now));
            // Small steps would only wear it out.
            if (Math.Abs(to.Azimuth - _sent.Azimuth) < 2 && Math.Abs(to.Elevation - _sent.Elevation) < 2) return;
            await rotator.SetPositionAsync(to.Azimuth, to.Elevation);
            _sent = to;
        }
        catch (RadioRefusedException x) { RotatorText.Text = x.Message; FollowBox.IsChecked = false; }
        catch (RadioException x) { if (_rotator == rotator) Disconnect(x.Message); }
        catch (InvalidOperationException x) { RotatorText.Text = x.Message; FollowBox.IsChecked = false; }
        finally { _asking = false; }
    }
}
