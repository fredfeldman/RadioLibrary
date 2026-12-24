using System.Numerics;
using RadioLibrary.Dsp;

namespace RadioLibrary.Demo;

/// <summary>Signals of every kind that the analyzer knows, around 0 Hz, with an amplitude of about 1.</summary>
public static class SimulatedSignals
{
    /// <param name="symbolRate">For data, in symbols a second. For Morse, in dots a second.</param>
    /// <param name="shift">For FSK, in Hz between neighbouring tones; for FM, the swing.</param>
    public static Complex[] Make(SignalKind kind, int rate, double seconds, double symbolRate = 1200, double shift = 1200, int seed = 1)
    {
        var random = new Random(seed);
        int count = (int)(rate * seconds);
        return kind switch
        {
            SignalKind.Noise => new Complex[count],
            SignalKind.Carrier => [.. Enumerable.Repeat(Complex.One, count)],
            SignalKind.Am => [.. Voice(rate, count, random).Select(v => new Complex(1 + 0.7 * v.Real, 0))],
            SignalKind.Dsb => [.. Voice(rate, count, random).Select(v => new Complex(v.Real, 0))],
            SignalKind.Usb => Voice(rate, count, random),
            SignalKind.Lsb => [.. Voice(rate, count, random).Select(Complex.Conjugate)],
            SignalKind.Nfm => Swing([.. Voice(rate, count, random).Select(v => v.Real * shift)], rate),
            SignalKind.Wfm => Broadcast(rate, seconds),
            SignalKind.Cw => Morse(rate, count, symbolRate, random),
            SignalKind.Ook => [.. Held(rate, count, symbolRate, () => random.Next(2)).Select(v => new Complex(v, 0))],
            SignalKind.Fsk2 => Swing(Held(rate, count, symbolRate, () => (random.Next(2) - 0.5) * shift), rate),
            SignalKind.Fsk4 => Swing(Smooth(Held(rate, count, symbolRate, () => (random.Next(4) - 1.5) * shift), rate / symbolRate * 0.4), rate),
            SignalKind.Msk => Swing(Smooth(Held(rate, count, symbolRate, () => (random.Next(2) - 0.5) * symbolRate / 2), rate / symbolRate * 0.6), rate),
            SignalKind.Bpsk => Pulses(rate, count, symbolRate, _ => random.Next(2) * 2 - 1),
            SignalKind.Qpsk => Pulses(rate, count, symbolRate, _ => Complex.FromPolarCoordinates(1, Math.PI / 4 * (2 * random.Next(4) + 1))),
            SignalKind.Pi4Qpsk => Pulses(rate, count, symbolRate, k => Complex.FromPolarCoordinates(1, Math.PI / 4 * (2 * random.Next(4) + k % 2))),
            SignalKind.Psk8 => Pulses(rate, count, symbolRate, _ => Complex.FromPolarCoordinates(1, Math.PI / 4 * random.Next(8))),
            SignalKind.Qam => Pulses(rate, count, symbolRate, _ => new Complex(random.Next(4) - 1.5, random.Next(4) - 1.5) / Math.Sqrt(2.5)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "There is no such signal."),
        };
    }

    /// <summary>Moves a signal and puts it into noise, as I and Q in turn.</summary>
    /// <param name="noise">The amplitude of the noise in each of I and Q.</param>
    public static float[] Send(ReadOnlySpan<Complex> signal, int rate, double offset, double amplitude, double noise, int seed = 1)
    {
        var random = new Random(seed);
        double phase = 2 * Math.PI * random.NextDouble();
        var iq = new float[2 * signal.Length];
        for (int n = 0; n < signal.Length; n++)
        {
            var z = signal[n] * Complex.FromPolarCoordinates(amplitude, phase + 2 * Math.PI * offset / rate * n);
            double size = noise * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())), angle = 2 * Math.PI * random.NextDouble();
            (iq[2 * n], iq[2 * n + 1]) = ((float)(z.Real + size * Math.Cos(angle)), (float)(z.Imaginary + size * Math.Sin(angle)));
        }
        return iq;
    }

    /// <summary>Something like speech: syllables of a gliding voice and of hiss, from 300 to 2800 Hz, without negative frequencies.</summary>
    private static Complex[] Voice(int rate, int count, Random random)
    {
        var sound = new Complex[count];
        for (int at = 0; at < count;)
        {
            int length = (int)(rate * (0.08 + 0.2 * random.NextDouble())), pause = random.Next(4) == 0 ? (int)(rate * 0.15 * random.NextDouble()) : 0;
            double pitch = 95 + 80 * random.NextDouble(), glide = 60 * (random.NextDouble() - 0.5), loud = 0.4 + 0.6 * random.NextDouble();
            double formant = 350 + 500 * random.NextDouble(), second = 1000 + 1300 * random.NextDouble();
            bool hiss = random.Next(5) == 0;
            var tones = Enumerable.Range(1, 40).Select(k =>
            {
                double hz = hiss ? 1200 + 1600 * random.NextDouble() : k * pitch;
                double size = hz is < 300 or > 2800 ? 0 : hiss ? 0.05 : 0.6 / (1 + Math.Pow((hz - formant) / 120, 2)) + 0.25 / (1 + Math.Pow((hz - second) / 150, 2)) + 0.01;
                return (Hz: hz, Size: size, Glide: hiss ? 0 : k * glide, Phase: 2 * Math.PI * random.NextDouble());
            }).Where(t => t.Size > 0).ToArray();
            for (int n = 0; n < length && at + n < count; n++)
            {
                double t = (double)n / rate, shape = loud * Math.Sin(Math.PI * n / length);
                foreach (var tone in tones) sound[at + n] += Complex.FromPolarCoordinates(shape * tone.Size, tone.Phase + 2 * Math.PI * (tone.Hz * t + tone.Glide * t * t));
            }
            at += length + pause;
        }
        double most = sound.Max(z => Math.Abs(z.Real)) + 1e-9;
        return [.. sound.Select(z => z / most)];
    }

    private static Complex[] Broadcast(int rate, double seconds)
    {
        var iq = new SimulatedBroadcast(rate) { Amplitude = 1, Noise = 0 }.Next(seconds);
        return [.. Enumerable.Range(0, iq.Length / 2).Select(n => new Complex(iq[2 * n], iq[2 * n + 1]))];
    }

    private static Complex[] Morse(int rate, int count, double dots, Random random)
    {
        string[] letters = [".-", "-...", "-.-.", "-..", ".", "..-.", "--.", "....", "..", ".---", "-.-", ".-..", "--", "-.", "---", ".--.", "--.-", ".-.", "...", "-", "..-"];
        var keys = new List<int>();
        while (keys.Count * rate / dots < count)
        {
            foreach (char mark in letters[random.Next(letters.Length)]) keys.AddRange(mark == '.' ? [1, 0] : [1, 1, 1, 0]);
            keys.AddRange(random.Next(5) == 0 ? [0, 0, 0, 0, 0, 0] : [0, 0]);
        }
        int next = 0;
        return [.. Smooth(Held(rate, count, dots, () => keys[Math.Min(next++, keys.Count - 1)]), rate * 0.004).Select(v => new Complex(v, 0))];
    }

    /// <summary>One value after the other, each held for a symbol.</summary>
    private static double[] Held(int rate, int count, double symbolRate, Func<double> next)
    {
        var values = new double[count];
        double at = 0.37, value = next();
        for (int n = 0; n < count; n++)
        {
            values[n] = value;
            if ((at += symbolRate / rate) >= 1) (at, value) = (at - 1, next());
        }
        return values;
    }

    /// <summary>Rounds the corners, by a mean over a time and then again.</summary>
    private static double[] Smooth(double[] values, double samples)
    {
        int width = Math.Max(1, (int)samples);
        for (int turn = 0; turn < 2; turn++)
        {
            var smooth = new double[values.Length];
            double sum = 0;
            for (int n = 0; n < values.Length; n++)
            {
                sum += values[n] - (n >= width ? values[n - width] : 0);
                smooth[n] = sum / width;
            }
            values = smooth;
        }
        return values;
    }

    private static Complex[] Swing(double[] hz, int rate)
    {
        double phase = 0;
        return [.. hz.Select(f => Complex.FromPolarCoordinates(1, phase += 2 * Math.PI * f / rate))];
    }

    /// <summary>Symbols as root-raised-cosine pulses with a roll-off of 0.35.</summary>
    private static Complex[] Pulses(int rate, int count, double symbolRate, Func<int, Complex> symbol)
    {
        const double a = 0.35;
        const int reach = 6;
        static double Pulse(double t)
        {
            if (Math.Abs(t) < 1e-6) return 1 - a + 4 * a / Math.PI;
            if (Math.Abs(Math.Abs(4 * a * t) - 1) < 1e-6) return a / Math.Sqrt(2) * ((1 + 2 / Math.PI) * Math.Sin(Math.PI / 4 / a) + (1 - 2 / Math.PI) * Math.Cos(Math.PI / 4 / a));
            return (Math.Sin(Math.PI * t * (1 - a)) + 4 * a * t * Math.Cos(Math.PI * t * (1 + a))) / (Math.PI * t * (1 - Math.Pow(4 * a * t, 2)));
        }
        var symbols = Enumerable.Range(0, (int)(count * symbolRate / rate) + 2 * reach + 2).Select(symbol).ToArray();
        var signal = new Complex[count];
        for (int n = 0; n < count; n++)
        {
            double t = n * symbolRate / rate + reach + 0.37;
            for (int k = (int)t - reach + 1; k <= (int)t + reach; k++) signal[n] += symbols[Math.Min(k, symbols.Length - 1)] * Pulse(t - k);
        }
        return signal;
    }
}
