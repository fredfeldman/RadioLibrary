using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RadioLibrary.Tests;

internal static class Wpf
{
    /// <summary>Runs on a thread that WPF accepts.</summary>
    public static void Run(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { error = e; }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Throw(error);
    }

    public static T Sized<T>(this T element, double width, double height) where T : FrameworkElement
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        return element;
    }

    public static Color[,] Render(this FrameworkElement element, double scale = 1)
    {
        int w = (int)(element.ActualWidth * scale), h = (int)(element.ActualHeight * scale);
        element.InvalidateVisual();
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var raw = new int[w * h];
        bitmap.CopyPixels(raw, w * 4, 0);
        var pixels = new Color[w, h];
        for (int i = 0; i < raw.Length; i++) pixels[i % w, i / w] = Color.FromRgb((byte)(raw[i] >> 16), (byte)(raw[i] >> 8), (byte)raw[i]);
        return pixels;
    }

    /// <summary>All plot and nothing else: 100 columns for 100 Hz from 0.</summary>
    public static T Bare<T>(this T display, double height = 20, double scale = 1) where T : RfDisplay
    {
        // Not that of the screen the tests happen to run on.
        VisualTreeHelper.SetRootDpi(display, new DpiScale(scale, scale));
        display.PlotMargin = new(0);
        display.AxisWidth = 0;
        display.FrequencyAxis = FrequencyAxisPlacement.None;
        display.CenterFrequency = 50;
        display.Span = 100;
        display.BinAlignment = BinAlignment.Edge;
        display.ReferenceLevel = 0;
        display.LevelRange = 100;
        display.ShowGrid = false;
        display.Palette = RfPalette.Grayscale;
        return display.Sized(100, height);
    }

    public static float[] Tone(int bin, int bins = 100, float level = 0, float floor = -100)
    {
        var levels = new float[bins];
        Array.Fill(levels, floor);
        levels[bin] = level;
        return levels;
    }
}
