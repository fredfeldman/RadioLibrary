using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using RadioLibrary.Audio;
using RadioLibrary.Dsp;
using RadioLibrary.Radio;

namespace RadioLibrary.Demo;

/// <summary>Controls a real radio.</summary>
public partial class RadioPage : UserControl
{
    private readonly SoundOutput _output = new() { Volume = 0.25 };
    private RadioControl? _radio;
    private RadioMonitor? _monitor;
    // What is shown comes from the radio, and need not be sent back.
    private bool _showing;

    public RadioPage()
    {
        InitializeComponent();
        Mode.ItemsSource = new[] { DemodMode.Usb, DemodMode.Lsb, DemodMode.Cw, DemodMode.Am, DemodMode.Nfm, DemodMode.Digu, DemodMode.Digl };
        Kind.SelectedIndex = 0;
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TuningDial.FrequencyProperty, typeof(TuningDial)).AddValueChanged(Dial, (_, _) =>
        {
            if (!_showing && Dial.Frequency > 0) _monitor?.Tune(Dial.Frequency);
        });
        Dispatcher.ShutdownStarted += (_, _) =>
        {
            // The radio must be left free, and on a thread that does not need this one.
            if (_radio is { } radio) Task.Run(async () => { if (_monitor is { } m) await m.StopAsync(); await radio.DisposeAsync(); }).Wait(3000);
            _output.Dispose();
        };
    }

    private void OnKind(object sender, SelectionChangedEventArgs e)
    {
        bool serial = Kind.SelectedIndex == 1;
        HostPanel.Visibility = serial ? Visibility.Collapsed : Visibility.Visible;
        PortPanel.Visibility = serial ? Visibility.Visible : Visibility.Collapsed;
        LoginPanel.Visibility = Kind.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (Kind.SelectedIndex == 0 && Host.Text == "") Host.Text = "127.0.0.1";
        if (Kind.SelectedIndex == 2 && Host.Text == "127.0.0.1") Host.Text = "";
        if (serial) Port.ItemsSource = IcomSerial.Ports();
    }

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        Connect.IsEnabled = false;
        if (_radio is not null) await Disconnect();
        else if (Create() is { } radio)
        {
            _radio = radio;
            var monitor = _monitor = new RadioMonitor(radio);
            monitor.Changed += state => Dispatcher.BeginInvoke(() => { if (monitor == _monitor) Show(state); });
            monitor.ProblemChanged += () => Dispatcher.BeginInvoke(() => { if (monitor == _monitor) ShowStatus(); });
            Status.Text = "Connecting…";
            _output.Start();
            monitor.Start();
        }
        Connect.Content = _radio is null ? "Connect" : "Disconnect";
        Kind.IsEnabled = HostPanel.IsEnabled = PortPanel.IsEnabled = LoginPanel.IsEnabled = _radio is null;
        Connect.IsEnabled = true;
    }

    private RadioControl? Create()
    {
        if (Kind.SelectedIndex == 0) return new RigctldControl(Host.Text.Trim());
        if (Kind.SelectedIndex == 1)
            return Port.SelectedItem is string port ? new IcomSerial(port, int.Parse((string)((ComboBoxItem)Baud.SelectedItem).Content, CultureInfo.InvariantCulture)) : null;
        var radio = new Ic9700(new(Host.Text, User.Text, Password.Password));
        radio.Sound += samples =>
        {
            Sound.Push(samples, Ic9700.SoundRate, 1);
            _output.Write(samples, Ic9700.SoundRate, 1);
        };
        return radio;
    }

    private async Task Disconnect()
    {
        var (monitor, radio) = (_monitor, _radio);
        (_monitor, _radio) = (null, null);
        if (monitor is not null) await monitor.StopAsync();
        if (radio is not null) await radio.DisposeAsync();
        _output.Stop();
        Controls.IsEnabled = false;
        Status.Text = "";
    }

    private void Show(RadioState state)
    {
        _showing = true;
        Dial.Frequency = state.Frequency;
        Mode.SelectedItem = state.Mode;
        Transmitting.Visibility = state.IsTransmitting ? Visibility.Visible : Visibility.Hidden;
        _showing = false;
        ShowStatus();
    }

    private void ShowStatus()
    {
        Controls.IsEnabled = _monitor?.State is not null;
        Status.Text = _monitor?.Problem ?? (_monitor?.State is null ? "Connecting…" : $"Connected to {_radio?.Name}");
    }

    private void OnMode(object sender, SelectionChangedEventArgs e)
    {
        if (!_showing && Mode.SelectedItem is DemodMode mode) _monitor?.SetMode(mode);
    }
}
