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
        window.Pages.SelectedIndex = 1;
        foreach (var (hz, mode) in SimulatedBand.Stations.Take(4))
        {
            window.Receiver.Listen(hz, mode);
            window.Receiver.Receive(2.5);
            window.Receiver.ShowStatus();
            Save("Receiver " + mode);
        }
        window.Receiver.Listen(SimulatedBand.Data[1].Hz, DemodMode.Nfm);
        window.Receiver.Receive(1.5);
        window.Receiver.FindOut();
        window.Receiver.ShowReport();
        window.Receiver.ShowStatus();
        Save("Analyzer");
        window.Receiver.ChooseBand(true);
        window.Receiver.Receive(5);
        window.Receiver.FindOut();
        window.Receiver.ShowReport();
        window.Receiver.ShowStatus();
        Save("Broadcast");
        window.Pages.SelectedIndex = 2;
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
