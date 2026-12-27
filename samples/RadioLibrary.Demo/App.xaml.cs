using RadioLibrary.Dsp;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RadioLibrary.Demo;

public partial class App : Application
{
    /// <summary><c>--snapshot folder</c> renders every preset to a PNG and ends.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        if (e.Args is not ["--snapshot", var folder])
        {
            window.Show();
            window.Start();
            return;
        }

        Directory.CreateDirectory(folder);
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Show();
        foreach (var preset in Preset.All)
        {
            window.Presets.SelectedItem = preset;
            window.Simulate(700);
            Save(preset.Name);
            window.In3D.IsChecked = true;
            window.OnIn3D(window, new());
            Save(preset.Name + " 3D");
            window.In3D.IsChecked = false;
            window.OnIn3D(window, new());
        }
        window.LeaveNoise();
        Save("Uneven receiver as received");
        window.Presets.SelectedItem = Preset.All[1];
        window.Simulate(700);
        window.ShowAnalysis();
        Save("Waterfall analysis");
        foreach (var mode in Enum.GetValues<WaterfallMode>())
        {
            window.Presets.SelectedItem = Preset.All[0];
            window.Presets.SelectedItem = Preset.All[1];
            window.Simulate(700);
            window.ShowMode(mode);
            Save("Waterfall " + mode);
        }
        window.Pages.SelectedIndex = 1;
        foreach (var (hz, mode) in SimulatedBand.Stations.Take(4))
        {
            window.Receiver.Listen(hz, mode);
            window.Receiver.Receive(2.5);
            window.Receiver.ShowStatus();
            Save("Receiver " + mode);
        }
        window.Receiver.SetSquelch(-60);
        window.Receiver.WatchAll(true);
        window.Receiver.Receive(2.5);
        window.Receiver.ShowStatus();
        Save("Receiver watching");
        window.Receiver.WatchAll(false);
        window.Receiver.SetSquelch(double.NaN);
        window.Receiver.Listen(SimulatedBand.Data[1].Hz, DemodMode.Nfm);
        window.Receiver.Receive(1.5);
        window.Receiver.FindOut();
        window.Receiver.ShowReport();
        window.Receiver.ShowStatus();
        Save("Analyzer");
        foreach (int n in new[] { 1, 2 })
        {
            window.Receiver.Listen(SimulatedBand.Data[n].Hz, DemodMode.Nfm);
            window.Receiver.Receive(1.5);
            window.Receiver.FindOut();
            window.Receiver.ShowReport();
            window.Receiver.UseReport();
            window.Receiver.Receive(2);
            window.Receiver.ShowStatus();
            Save("Data " + SimulatedBand.Data[n].Kind);
        }
        window.Receiver.ChooseBand(2);
        foreach (var station in SimulatedText.Stations)
        {
            window.Receiver.Listen(station.Hz, station.Mode);
            window.Receiver.Decode(station.Decoder);
            window.Receiver.Receive(16);
            window.Receiver.ShowStatus();
            Save("Text " + station.Decoder.Split(',')[0]);
        }
        window.Receiver.Decode("No decoder");
        window.Receiver.ChooseBand(1);
        window.Receiver.Receive(5);
        window.Receiver.FindOut();
        window.Receiver.ShowReport();
        window.Receiver.ShowStatus();
        Save("Broadcast");
        window.Pages.SelectedIndex = 2;
        Save("Radio control");
        window.Pages.SelectedIndex = 3;
        window.Sky.Clock = () => new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        window.Sky.ShowExamples();
        window.Sky.JumpTo(40);
        Save("Satellites");
        window.Pages.SelectedIndex = 4;
        foreach (var preset in AudioPreset.All)
        {
            window.AudioPresets.SelectedItem = preset;
            window.SimulateSound(2.35);
            Save("Audio " + preset.Name);
        }
        Shutdown();

        void Save(string name)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var content = (FrameworkElement)window.Content;
            // Pixel for pixel as on this screen.
            double scale = VisualTreeHelper.GetDpi(content).DpiScaleX;
            var bitmap = new RenderTargetBitmap((int)(content.ActualWidth * scale), (int)(content.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
            using var file = File.Create(Path.Combine(folder, name.Replace(' ', '-').ToLowerInvariant() + ".png"));
            encoder.Save(file);
        }
    }
}
