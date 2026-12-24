using System.Numerics;

namespace RadioLibrary.Dsp.Tests;

internal static class Signals
{
    /// <summary>A modulated tone: a transmitter for each mode, to test the receiver against.</summary>
    public static float[] Transmit(DemodMode mode, double tone, int rate, double seconds, double offset = 0, double amplitude = 0.1, double noise = 0, double deviation = 0)
    {
        var random = new Random(1);
        var iq = new float[(int)(rate * seconds) * 2];
        if (deviation == 0) deviation = mode == DemodMode.Wfm ? 37500 : 2500;
        for (int n = 0; n < iq.Length / 2; n++)
        {
            double t = (double)n / rate, a = 2 * Math.PI * tone * t;
            Complex z = mode switch
            {
                DemodMode.Am or DemodMode.Sam => 1 + 0.5 * Math.Sin(a),
                DemodMode.Nfm or DemodMode.Wfm => Complex.FromPolarCoordinates(1, -deviation / tone * Math.Cos(a)),
                DemodMode.Usb or DemodMode.Digu => Complex.FromPolarCoordinates(1, a),
                DemodMode.Lsb or DemodMode.Digl => Complex.FromPolarCoordinates(1, -a),
                DemodMode.Dsb => Math.Sin(a),
                _ => 1,
            };
            z *= Complex.FromPolarCoordinates(amplitude, 2 * Math.PI * offset * t);
            if (noise > 0) z += new Complex(noise * Gauss(random), noise * Gauss(random));
            (iq[2 * n], iq[2 * n + 1]) = ((float)z.Real, (float)z.Imaginary);
        }
        return iq;
    }

    public static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    public static float[] Receive(Receiver receiver, float[] iq, int block = 4096)
    {
        var sound = new List<float>();
        for (int i = 0; i < iq.Length; i += 2 * block) sound.AddRange(receiver.Process(iq.AsSpan(i, Math.Min(2 * block, iq.Length - i))));
        return [.. sound];
    }

    /// <summary>The strongest tone in the last part of the sound: frequency, amplitude, and dB over all else.</summary>
    public static (double Hz, double Amplitude, double Purity) Tone(float[] sound, int rate)
    {
        const int size = 16384;
        var fft = new Fft(size);
        var window = Fft.Window(FftWindow.BlackmanHarris, size);
        var data = new Complex[size];
        for (int i = 0; i < size; i++) data[i] = sound[^(size - i)] * window[i];
        fft.Transform(data);
        var power = data[..(size / 2)].Select(z => z.Real * z.Real + z.Imaginary * z.Imaginary).ToArray();
        int top = Array.IndexOf(power, power[8..].Max());
        double tone = 0, rest = 0;
        for (int i = 0; i < power.Length; i++) if (Math.Abs(i - top) <= 6) tone += power[i]; else rest += power[i];
        double noiseWidth = window.Sum(w => w * w);
        return (top * (double)rate / size, Math.Sqrt(4 * tone / (noiseWidth * size)), 10 * Math.Log10(tone / (rest + 1e-30)));
    }
}
