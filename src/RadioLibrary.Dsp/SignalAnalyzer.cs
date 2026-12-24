using System.Numerics;

namespace RadioLibrary.Dsp;

/// <summary>
/// Looks at one signal among IQ samples, and tells what it is and which demodulator fits.
/// </summary>
/// <remarks>
/// It takes about a second of samples: with less, slow data cannot be told from other things. It works by itself on what it is
/// given and keeps nothing, so it may be used from any thread. It needs some tens of
/// milliseconds, and more for wide signals: too long for a thread that draws.
/// </remarks>
/// <param name="sampleRate">Of the IQ samples, in Hz.</param>
public sealed class SignalAnalyzer(int sampleRate)
{
    /// <param name="iq">I and Q in turn.</param>
    /// <param name="offset">In Hz from the centre, near which the signal is.</param>
    /// <param name="reach">In Hz, how far from <paramref name="offset"/> a signal may begin.</param>
    public SignalReport Analyze(ReadOnlySpan<float> iq, double offset = 0, double reach = 4000)
    {
        if (iq.Length % 2 != 0) throw new ArgumentException("IQ samples come in pairs.", nameof(iq));
        if (iq.Length / 2 < Math.Max(2048, sampleRate / 20)) throw new ArgumentException("The analyzer needs at least a twentieth of a second, and 2048 samples.", nameof(iq));
        if (Occupied(iq, offset, reach) is not { } band) return new() { Kind = SignalKind.Noise, Confidence = 0.9, Offset = offset };

        var signal = Isolate(iq, band, out double rate, out double noise);
        var report = new Look(signal, rate, noise, band.Width).Judge(band.Middle - offset, band.LowHeavy) with { Bandwidth = band.Width, SignalToNoise = band.SignalToNoise };
        // In so much noise the four tones of DMR and the like run together, and look like a voice.
        if (report.Kind == SignalKind.Nfm && band.SignalToNoise < 13) report = report with { Confidence = 0.5 };
        report = report with { Offset = band.Middle + report.Offset, Confidence = Math.Round(report.Confidence * Math.Clamp((band.SignalToNoise + 2) / 12, 0.2, 1), 2) };
        return report with { Settings = Suggest(report, offset) };
    }

    // ── Where the signal is ──

    /// <param name="Density">Of the noise, as power per Hz.</param>
    /// <param name="LowHeavy">From -1 to 1, how much more of the power is in the lower half.</param>
    private readonly record struct Band(double Low, double High, double Density, double SignalToNoise, double LowHeavy)
    {
        public double Width => High - Low;
        public double Middle => (High + Low) / 2;
    }

    private Band? Occupied(ReadOnlySpan<float> iq, double offset, double reach)
    {
        int count = iq.Length / 2, size = 1024;
        while (size < 65536 && size * 8 < count && sampleRate / (double)size > 12) size *= 2;
        var fft = new Fft(size);
        var window = Fft.Window(FftWindow.BlackmanHarris, size);
        double scale = 1 / (window.Sum(w => w * w) * sampleRate), hz = (double)sampleRate / size;
        var work = new Complex[size];
        var power = new double[size];
        int turns = 0;
        for (int at = 0; at + size <= count; at += size / 2, turns++)
        {
            for (int n = 0; n < size; n++) work[n] = new Complex(iq[2 * (at + n)], iq[2 * (at + n) + 1]) * window[n];
            fft.Transform(work);
            for (int n = 0; n < size; n++)
            {
                var z = work[(n + size / 2) % size];
                power[n] += (z.Real * z.Real + z.Imaginary * z.Imaginary) * scale;
            }
        }
        for (int n = 0; n < size; n++) power[n] /= turns;

        // The quietest quarter is noise, also when a broadcast station fills most of what is received.
        var sorted = power.Order().ToArray();
        double floor = sorted[(size / 8)..(size / 4)].Average();
        // Those bins are the quiet ones by chance too.
        floor *= 1 + 1.1 / Math.Sqrt(turns * 0.8);
        if (floor <= 0) floor = 1e-30;
        double limit = floor * (1 + 7 / Math.Sqrt(turns) + 0.6);
        bool Above(int n) => (power[Math.Max(n - 1, 0)] + power[n] + power[Math.Min(n + 1, size - 1)]) / 3 > limit;
        double HzAt(int n) => (n - size / 2) * hz;

        int middle = Math.Clamp((int)Math.Round(offset / hz) + size / 2, 0, size - 1), start = -1;
        for (int d = 0; d * hz <= reach && start < 0; d++)
        {
            if (middle + d < size && Above(middle + d)) start = middle + d;
            else if (middle - d >= 0 && Above(middle - d)) start = middle - d;
        }
        if (start < 0) return null;
        // A strong signal reaches far out, and into its neighbours. What is 30 dB weaker than the signal is not counted to
        // it. A carrier does not count for that, because a quiet voice may be as weak against it.
        int from = Math.Max(0, start - (int)(1500 / hz)), to = Math.Min(size - 1, start + (int)(1500 / hz)), strongest = from;
        for (int n = from; n <= to; n++) if (power[n] > power[strongest]) strongest = n;
        for (int n = from; n <= to; n++) if (Math.Abs(n - strongest) > 4) limit = Math.Max(limit, power[n] / 1000);
        // The two tones of slow data may have a gap between them.
        int low = start, high = start;
        for (bool more = true; more;)
        {
            more = false;
            int gap = (int)(Math.Clamp((high - low) * hz * 0.3, 1000, 5000) / hz);
            for (int n = high + 1; n <= Math.Min(size - 1, high + gap); n++) if (Above(n)) { (high, more) = (n, true); break; }
            for (int n = low - 1; n >= Math.Max(0, low - gap); n--) if (Above(n)) { (low, more) = (n, true); break; }
        }

        double Over(int n) => Math.Max(0, power[n] - floor);
        double total = 0, side = 0;
        int peak = low;
        for (int n = low; n <= high; n++)
        {
            total += Over(n);
            if (power[n] > power[peak]) peak = n;
        }
        // A carrier can be so much stronger than what is on it that 99 % would be the carrier alone.
        bool Carrier(int n) => Math.Abs(n - peak) <= 4;
        double beside = 0;
        for (int n = low; n <= high; n++)
        {
            if (Carrier(n)) continue;
            side += Over(n);
            beside += power[n] - floor;
        }
        bool apart = side < total * 0.7 && beside > 4 * floor * Math.Sqrt((high - low + 1.0) / turns);
        double edge = apart ? side * 0.01 : total * 0.005, all = apart ? side : total, sum = 0, half = 0;
        int first = low, last = high;
        for (int n = low; n <= high; n++)
        {
            if (!apart || !Carrier(n)) sum += Over(n);
            if (sum < edge) first = n + 1;
            if (sum < all - edge) last = n + 1;
        }
        if (apart) (first, last) = (Math.Min(first, peak), Math.Max(last, peak));
        last = Math.Clamp(last, first, size - 1);
        for (int n = first; n <= (first + last) / 2; n++) half += Over(n);
        double width = (last - first + 1) * hz;
        return new(HzAt(first) - hz / 2, HzAt(last) + hz / 2, floor, 10 * Math.Log10(total * hz / (floor * width)), Math.Clamp(2 * half / total - 1, -1, 1));
    }

    /// <summary>The signal by itself, around 0 Hz, at about eight times its bandwidth.</summary>
    private Complex[] Isolate(ReadOnlySpan<float> iq, Band band, out double rate, out double noise)
    {
        double pass = band.Width * 1.25 + 40;
        int down = Math.Max(1, (int)(sampleRate / (8 * pass)));
        rate = (double)sampleRate / down;
        int count = iq.Length / 2;
        float[] i = new float[count], q = new float[count];
        double step = -2 * Math.PI * band.Middle / sampleRate;
        for (int n = 0; n < count; n++)
        {
            float c = (float)Math.Cos(step * n), s = (float)Math.Sin(step * n);
            (i[n], q[n]) = (iq[2 * n] * c - iq[2 * n + 1] * s, iq[2 * n] * s + iq[2 * n + 1] * c);
        }
        noise = band.Density * Math.Min(pass, sampleRate);
        if (pass < sampleRate * 0.9)
        {
            var taps = FirDesign.LowPass(pass / 2, Math.Min(pass * 0.3, sampleRate - pass), sampleRate, 60);
            Fir fi = new(taps, down), fq = new(taps, down);
            float[] oi = new float[fi.MaxOutput(count)], oq = new float[oi.Length];
            count = fi.Process(i, oi);
            fq.Process(q, oq);
            (i, q) = (oi, oq);
            // The filter fills up at first.
            int skip = Math.Min(count / 4, taps.Length / down + 1);
            (i, q, count) = (i[skip..], q[skip..], count - skip);
        }
        var signal = new Complex[count];
        for (int n = 0; n < count; n++) signal[n] = new(i[n], q[n]);
        return signal;
    }

    // ── What to do with it ──

    private static ReceiverSettings? Suggest(SignalReport r, double tuned)
    {
        ReceiverSettings For(DemodMode mode, double offset, double half) => ReceiverSettings.For(mode) with { Offset = offset, FilterLow = -half, FilterHigh = half };
        double wide = r.Bandwidth * 0.6 + 100;
        switch (r.Kind)
        {
            case SignalKind.Am:
                return For(DemodMode.Am, r.Offset, Math.Clamp(wide, 3000, 10000));
            case SignalKind.Dsb:
                return For(DemodMode.Dsb, r.Offset, Math.Clamp(wide, 2000, 5000));
            case SignalKind.Nfm:
                return For(DemodMode.Nfm, r.Offset, Math.Clamp(wide, 4000, 25000)) with { Deviation = Math.Clamp(r.Bandwidth / 2 - 1500, 2500, 15000) };
            case SignalKind.Wfm:
                return ReceiverSettings.For(DemodMode.Wfm) with { Offset = r.Offset };
            case SignalKind.Carrier or SignalKind.Cw:
                return ReceiverSettings.For(DemodMode.Cw) with { Offset = r.Offset };
            case SignalKind.Usb or SignalKind.Lsb:
                bool upper = r.Kind == SignalKind.Usb;
                // The carrier is not sent: it lies about 300 Hz beside the voice, or where the user has tuned.
                double edge = r.Offset + (upper ? -1 : 1) * r.Bandwidth / 2, beside = upper ? edge - tuned : tuned - edge;
                return ReceiverSettings.For(upper ? DemodMode.Usb : DemodMode.Lsb) with { Offset = beside is > -100 and < 700 ? tuned : edge - (upper ? 300 : -300) };
            case SignalKind.Ook:
                return For(DemodMode.Am, r.Offset, Math.Max(wide, 500)) with { AudioCutoff = Math.Max(500, wide) };
            case SignalKind.Fsk2 or SignalKind.Fsk4 or SignalKind.Msk when r.Bandwidth > 3000:
                return For(DemodMode.Nfm, r.Offset, wide) with { AudioCutoff = Math.Max(3400, (r.SymbolRate ?? 0) * 1.2), Deviation = Math.Max(1000, r.Bandwidth / 2) };
            case SignalKind.Unknown or SignalKind.Noise:
                return null;
            default:
                // Narrow data goes to a decoder as sound around 1500 Hz, and the rest as it is.
                return r.Bandwidth <= 3000 ? ReceiverSettings.For(DemodMode.Digu) with { Offset = r.Offset - 1500 } : For(DemodMode.Raw, r.Offset, wide);
        }
    }

    // ── What it is ──

    /// <summary>One signal around 0 Hz, and the signs of what it is.</summary>
    private sealed class Look
    {
        private readonly Complex[] _all;
        private readonly double _rate, _noise, _power, _width;

        public Look(Complex[] signal, double rate, double noise, double width)
        {
            (_all, _rate, _width) = (signal, rate, width);
            double power = signal.Average(Power);
            _noise = Math.Min(noise, power * 0.9);
            _power = power - _noise;
        }

        private static double Power(Complex z) => z.Real * z.Real + z.Imaginary * z.Imaginary;

        /// <summary>How sure a measure makes: a half at the limit, all at <paramref name="clear"/>.</summary>
        private static double Sure(double value, double limit, double clear) => 0.5 + 0.5 * Math.Clamp((value - limit) / (clear - limit), 0, 1);

        private static SignalReport Say(SignalKind kind, double confidence, double offset = 0, double? symbols = null, double? shift = null) =>
            new() { Kind = kind, Confidence = confidence, Offset = offset, SymbolRate = symbols, Shift = shift };

        public SignalReport Judge(double fromTuned, double lowHeavy)
        {
            var (carrierHz, carrier) = Line(_all);
            if (Keyed(carrierHz, carrier) is { } keyed) return keyed;

            double unsteady = Unsteadiness(_all);
            if (carrier > 0.3 && _width > 400 && Amplitude(carrierHz, unsteady) is { } am) return am;
            if (carrier > 0.9 && unsteady < 0.05) return Say(SignalKind.Carrier, _width > 400 ? 0.4 : Sure(carrier, 0.9, 0.97), carrierHz);
            if (unsteady < 0.06) return Angle(unsteady);
            if (Phase() is { } phase) return phase;
            if (unsteady < 0.12) return Angle(unsteady);

            // What is left has no carrier and no clock: a voice, or data of a kind not known here.
            var (doubledHz, doubled) = Doubled();
            // Slower than any voice, it can only be data, of which too little was heard to find the clock.
            if (_width < 600 && doubled > 0.4) return Say(SignalKind.Bpsk, 0.8 * Sure(doubled, 0.4, 0.8), doubledHz / 2);
            if (doubled > 0.6) return Say(SignalKind.Dsb, Sure(doubled, 0.6, 0.85), doubledHz / 2);
            double talk = Syllables();
            if (_width is > 800 and < 6000 && talk > 0.25)
            {
                // Against the tuned frequency if that is at one edge, or else by voices being strongest at low tones.
                double low = fromTuned - _width / 2, high = fromTuned + _width / 2;
                bool above = low is > -150 and < 800, below = high is < 150 and > -800;
                if (above != below) return Say(above ? SignalKind.Usb : SignalKind.Lsb, 0.6 + 0.35 * Math.Clamp(talk - 0.25, 0, 1));
                return Say(lowHeavy > 0 ? SignalKind.Usb : SignalKind.Lsb, 0.4 + 0.3 * Math.Abs(lowHeavy));
            }
            return Say(SignalKind.Unknown, 0.3);
        }

        /// <summary>The strongest line in the spectrum, and the part of the signal that is in it.</summary>
        private (double Hz, double Part) Line(Complex[] x, bool noisy = true)
        {
            int size = 256;
            while (size < x.Length && size < 131072) size *= 2;
            int count = Math.Min(size, x.Length), reach = 2 * size / count;
            var work = new Complex[size];
            double sum = 0;
            for (int n = 0; n < count; n++)
            {
                work[n] = x[n] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * n / count));
                sum += Power(work[n]);
            }
            new Fft(size).Transform(work);
            var power = work.Select(Power).ToArray();
            int top = Array.IndexOf(power, power.Max());
            double At(int d) => power[(top + d + size) % size];
            double line = Enumerable.Range(-reach, 2 * reach + 1).Sum(At), middle = (At(1) - At(-1)) / (At(0) + At(1) + At(-1) + 1e-300);
            double hz = (top >= size / 2 ? top - size : top) + middle;
            // Noise makes the whole larger, but not the line.
            double clean = noisy ? _power / (_power + _noise) : 1;
            return (hz * _rate / size, Math.Min(1, line / (sum * size + 1e-300) / clean));
        }

        /// <summary>The line at twice the carrier that shows when the signal only goes to and fro. The strong parts tell best.</summary>
        private (double Hz, double Part) Doubled()
        {
            double limit = _all.Select(z => z.Magnitude).Order().ElementAt(_all.Length * 7 / 10);
            (double Hz, double Part) Strong(int times) => Line([.. _all.Select(z => z.Magnitude > limit ? Complex.FromPolarCoordinates(1, times * z.Phase) : 0)], false);
            // What there would be if all of the strong parts had one phase
            double all = Strong(0).Part;
            var (hz, part) = Strong(2);
            // One tone alone has such a line as well, but then it is there without doubling too.
            return (hz, Strong(1).Part > part * 0.6 ? 0 : Math.Min(1, part / all));
        }

        /// <summary>How much the strength changes beyond what noise does. 0 is constant, 1 is as in noise.</summary>
        private double Unsteadiness(Complex[] x)
        {
            double mean = x.Average(Power), square = x.Average(z => Power(z) * Power(z)), signal = Math.Max(mean - _noise, mean * 0.1);
            return Math.Max(0, (square - mean * mean - 2 * signal * _noise - _noise * _noise) / (signal * signal));
        }

        /// <summary>How much the strength changes from one twentieth of a second to the next.</summary>
        private double Syllables()
        {
            int block = Math.Max(1, (int)(_rate * 0.05)), count = _all.Length / block;
            if (count < 4) return 0;
            var power = Enumerable.Range(0, count).Select(b => _all.AsSpan(b * block, block).ToArray().Average(Power) - _noise).ToArray();
            double mean = power.Average();
            return Math.Sqrt(power.Average(p => (p - mean) * (p - mean))) / mean;
        }

        // ── On and off ──

        private SignalReport? Keyed(double hz, double carrier)
        {
            // A little smoothing, much shorter than a symbol
            int width = Math.Max(1, (int)(_rate / Math.Max(_width, 60) / 2));
            var strength = Mean([.. _all.Select(z => z.Magnitude)], width);
            var sorted = strength.Order().ToArray();
            double high = sorted[(int)(sorted.Length * 0.9)], low = sorted[(int)(sorted.Length * 0.03)], limit = (high + Math.Min(low, high / 2)) / 2;
            var on = strength.Where(v => v > limit).ToArray();
            var off = strength.Where(v => v <= limit).ToArray();
            double duty = (double)on.Length / strength.Length;
            if (duty is < 0.05 or > 0.93) return null;

            double onMean = on.Average(), offMean = off.Average();
            double spread = Math.Sqrt(Math.Max(0, on.Average(v => (v - onMean) * (v - onMean)) - _noise / 2)) / onMean;
            double between = strength.Count(v => v > high * 0.3 && v < high * 0.7) / (double)strength.Length;
            double rest = Math.Sqrt(Math.Max(0, off.Average(v => v * v) - _noise)) / onMean;
            if (spread > 0.22 || between > 0.3 || rest > 0.4) return null;
            // The carrier is there whenever it is on: its line has as much of the power as it is on for.
            if (carrier < duty * 0.45) return null;

            // The times between changes are whole numbers of one time.
            // Shorter ones do not fit into the bandwidth: that is noise.
            var runs = Runs(strength, high * 0.4, high * 0.6);
            runs.RemoveAll(r => r < _rate / _width / 2);
            if (runs.Count < 6) return Say(SignalKind.Cw, 0.4, hz);
            var (unit, misfit) = Unit(runs);
            double confidence = 0.55 + 0.45 * Math.Clamp(1 - Math.Max(misfit / 0.15, Math.Max(spread / 0.22, between / 0.3)) + 0.3, 0, 1);
            double rate = _rate / unit;
            // Morse is slow, and has ones and threes, but no twos.
            int twos = runs.Count(r => r / unit is > 1.6 and < 2.4);
            return rate < 70 && twos < runs.Count * (rate < 40 ? 0.3 : 0.15) ? Say(SignalKind.Cw, confidence, hz, rate) : Say(SignalKind.Ook, confidence, hz, rate);
        }

        /// <summary>The times between changes. Noise around the middle does not count as one.</summary>
        private static List<double> Runs(double[] x, double low, double high)
        {
            var runs = new List<double>();
            bool now = x[0] > (low + high) / 2;
            double from = -1;
            for (int n = 1; n < x.Length; n++)
            {
                if (now ? x[n] >= low : x[n] <= high) continue;
                if (from >= 0) runs.Add(n - from);
                (from, now) = (n, !now);
            }
            return runs;
        }

        /// <summary>The time of which all others are multiples, and how far they are from it, as a part of it.</summary>
        private static (double Unit, double Misfit) Unit(List<double> runs)
        {
            var sorted = runs.Order().ToArray();
            double guess = sorted[..Math.Max(1, sorted.Length / 5)].Average(), best = guess, least = double.MaxValue;
            for (double unit = guess * 0.75; unit < guess * 1.25; unit *= 1.002)
            {
                double miss = runs.Where(r => r < unit * 8.5).Select(r => Math.Abs(r / unit - Math.Max(1, Math.Round(r / unit)))).DefaultIfEmpty(1).Average();
                if (miss < least) (least, best) = (miss, unit);
            }
            var near = runs.Where(r => r < best * 8.5).ToArray();
            return (near.Sum() / near.Sum(r => Math.Max(1, Math.Round(r / best))), least);
        }

        private static double[] Mean(double[] x, int width)
        {
            if (width <= 1) return x;
            var mean = new double[x.Length - width + 1];
            double sum = x[..width].Sum();
            for (int n = 0; n < mean.Length; n++)
            {
                mean[n] = sum / width;
                if (n + width < x.Length) sum += x[n + width] - x[n];
            }
            return mean;
        }

        // ── Amplitude ──

        /// <summary>A carrier with sidebands that only make it stronger and weaker.</summary>
        private SignalReport? Amplitude(double hz, double unsteady)
        {
            // The carrier by itself, by a mean over a fortieth of a second
            var still = _all.Select((z, n) => z * Complex.FromPolarCoordinates(1, -2 * Math.PI * hz / _rate * n)).ToArray();
            int width = Math.Max(2, (int)(_rate / 40));
            if (still.Length < width * 4) return null;
            double[] re = Mean([.. still.Select(z => z.Real)], width), im = Mean([.. still.Select(z => z.Imaginary)], width);
            double along = 0, across = 0;
            for (int n = 0; n < re.Length; n++)
            {
                var carrier = new Complex(re[n], im[n]);
                var z = still[n + width / 2] * Complex.Conjugate(carrier) / Math.Max(carrier.Magnitude, 1e-30);
                along += (z.Real - carrier.Magnitude) * (z.Real - carrier.Magnitude);
                across += z.Imaginary * z.Imaginary;
            }
            along = along / re.Length - _noise / 2;
            across = Math.Max(0, across / re.Length - _noise / 2);
            // Enough to be more than chance in the noise
            double least = Math.Max(_noise * 0.04, _power * 0.0005);
            // A quiet voice on FM turns the carrier to and fro, and leaves its strength alone.
            if (across > least && across > along * 3 && unsteady < 0.05 && _width > 2000) return Say(SignalKind.Nfm, 0.7);
            if (along < least || across > along * 0.3) return null;
            return Say(SignalKind.Am, Sure(1 - across / along, 0.7, 0.95), hz);
        }

        // ── Frequency ──

        /// <summary>The frequency from moment to moment, in Hz.</summary>
        private double[] Turning()
        {
            // More would only take longer.
            var turn = new double[Math.Min(_all.Length - 1, 131072)];
            for (int n = 0; n < turn.Length; n++) turn[n] = (_all[n + 1] * Complex.Conjugate(_all[n])).Phase * _rate / (2 * Math.PI);
            return Mean(turn, Math.Max(1, (int)(_rate / _width / 2)));
        }

        private SignalReport Angle(double unsteady)
        {
            var hz = Turning();
            double middle = hz.Average();

            if (Data(hz) is { } data) return data;
            if (_width > 60e3) return Say(SignalKind.Wfm, Sure(0.12 - unsteady, 0.02, 0.1));
            if (_width > 2000) return Say(SignalKind.Nfm, 0.9 * Sure(0.12 - unsteady, 0.02, 0.1));
            return Say(SignalKind.Unknown, 0.3, middle);
        }

        /// <summary>Tones with a clock.</summary>
        private SignalReport? Data(double[] hz)
        {
            // Several ways to find the clock, because each fails for some signals. The right one gives the clearest tones.
            var clocks = new List<double>();
            List<double> changes = [];
            foreach (int width in new[] { 1, Math.Max(2, (int)(_rate / _width / 2)) })
            {
                var smooth = Mean(hz, width);
                var change = new double[smooth.Length - width];
                for (int n = 0; n < change.Length; n++) change[n] = Math.Pow(smooth[n + width] - smooth[n], 2);
                foreach (bool lowest in new[] { true, false }) clocks.AddRange(Clocks(change, _width / 40, _width * 1.6, lowest).Take(1));
                var sorted = smooth.Order().ToArray();
                double low = sorted[sorted.Length / 10], high = sorted[sorted.Length * 9 / 10];
                var runs = Runs(smooth, low + (high - low) * 0.35, low + (high - low) * 0.65);
                changes = runs;
                if (runs.Count > 10 && Unit(runs) is { Misfit: < 0.15 } unit) clocks.Add(_rate / unit.Unit);
            }
            // Slow tones look clear at any moment, so the changes must come at the clock as well.
            double Misfit(double clock) => changes.Count == 0 ? 0 : changes.Average(c => Math.Abs(c * clock / _rate - Math.Max(1, Math.Round(c * clock / _rate))));
            return clocks.Select(c => (Report: Tones(hz, c), Clock: c)).Where(c => c.Report is not null)// A voice can look like four blurred tones by chance.
                .Where(c => c.Report!.Kind != SignalKind.Fsk4 || c.Report.Confidence > 0.7)
                .OrderBy(c => Misfit(c.Clock) - 0.2 * c.Report!.Confidence).FirstOrDefault().Report;
        }

        private SignalReport? Tones(double[] raw, double clock)
        {
            double perSymbol = _rate / clock;
            if (raw.Length / perSymbol < 20) return null;
            var hz = Mean(raw, Math.Max(1, (int)(perSymbol * 0.4)));

            // At the best moment within a symbol, the tones are clearest.
            (double Left, double[] Tones) two = (1, []), four = (1, []);
            for (int phase = 0; phase < 16; phase++)
            {
                var at = Sampled(hz, perSymbol, phase / 16.0);
                var a = Levels(at, 2);
                if (a.Left < two.Left) two = a;
                var b = Levels(at, 4);
                if (b.Left < four.Left) four = b;
            }
            double shift2 = two.Tones.Length == 2 ? two.Tones[1] - two.Tones[0] : 0;
            if (two.Left < 0.15)
            {
                double middle = (two.Tones[0] + two.Tones[1]) / 2, index = shift2 / clock, sure = Sure(0.15 - two.Left, 0, 0.1);
                return Say(index < 0.72 ? SignalKind.Msk : SignalKind.Fsk2, sure, middle, clock, shift2);
            }
            if (four.Left < 0.07 && four.Left < two.Left * 0.3)
            {
                double shift = (four.Tones[3] - four.Tones[0]) / 3;
                // Evenly spaced, or they are not tones but chance
                bool even = Enumerable.Range(0, 3).All(k => Math.Abs((four.Tones[k + 1] - four.Tones[k]) / shift - 1) < 0.25);
                if (even) return Say(SignalKind.Fsk4, Sure(0.07 - four.Left, 0, 0.045), four.Tones.Average(), clock, shift);
            }
            return null;
        }

        private static double[] Sampled(double[] x, double step, double phase)
        {
            var at = new List<double>();
            for (double t = phase * step; t < x.Length - 1 && at.Count < 10000; t += step)
            {
                int n = (int)t;
                at.Add(x[n] + (x[n + 1] - x[n]) * (t - n));
            }
            return [.. at];
        }

        /// <summary>The best few levels for values, and the part of their variance that is left around those.</summary>
        private static (double Left, double[] Levels) Levels(double[] x, int count)
        {
            var sorted = x.Order().ToArray();
            var levels = Enumerable.Range(0, count).Select(k => sorted[(int)((k + 0.5) / count * sorted.Length)]).ToArray();
            double low = sorted[(int)(0.04 * sorted.Length)], high = sorted[(int)(0.96 * (sorted.Length - 1))];
            for (int k = 0; k < count; k++) levels[k] = low + (high - low) * k / (count - 1);
            double rest = 0;
            for (int turn = 0; turn < 12; turn++)
            {
                var sum = new double[count];
                var members = new int[count];
                rest = 0;
                foreach (double v in x)
                {
                    int near = 0;
                    for (int k = 1; k < count; k++) if (Math.Abs(v - levels[k]) < Math.Abs(v - levels[near])) near = k;
                    (sum[near], members[near]) = (sum[near] + v, members[near] + 1);
                    rest += (v - levels[near]) * (v - levels[near]);
                }
                // Every one must be used, or there are fewer.
                if (members.Any(m => m < x.Length * 0.3 / count)) return (1, levels);
                for (int k = 0; k < count; k++) levels[k] = sum[k] / members[k];
            }
            double mean = x.Average(), all = x.Sum(v => (v - mean) * (v - mean));
            return (rest / (all + 1e-300), levels);
        }

        /// <summary>The frequencies with which something repeats, strongest first.</summary>
        /// <param name="lowest">Whether to take the lowest of several that are multiples.</param>
        private List<double> Clocks(double[] x, double low, double high, bool lowest)
        {
            int size = 256;
            while (size * 2 <= x.Length && size < 131072) size *= 2;
            double mean = x.Average(), step = _rate / size;
            var work = new Complex[size];
            for (int n = 0; n < Math.Min(size, x.Length); n++) work[n] = (x[n] - mean) * (0.5 - 0.5 * Math.Cos(2 * Math.PI * n / size));
            new Fft(size).Transform(work);
            int first = Math.Max(3, (int)(low / step)), last = Math.Min(size / 2 - 2, (int)(high / step));
            if (last - first < 8) return [];
            var power = work[..(size / 2)].Select(Power).ToArray();
            double floor = power[first..(last + 1)].Order().ElementAt((last - first) / 2);
            var clocks = new List<double>();
            for (int turn = 0; turn < 3; turn++)
            {
                int top = first;
                for (int n = first; n <= last; n++) if (power[n] > power[top]) top = n;
                foreach (int part in lowest ? [5, 4, 3, 2] : Array.Empty<int>())
                {
                    int near = (int)Math.Round((double)top / part), best = near;
                    if (near < first) continue;
                    for (int n = near - 1; n <= near + 1; n++) if (power[n] > power[best]) best = n;
                    if (power[best] > power[top] * 0.3) { top = best; break; }
                }
                // In noise, the highest of n is about ln n / ln 2 times the middle one.
                if (power[top] < 3.5 * floor * Math.Log2(last - first)) break;
                double middle = (power[top + 1] - power[top - 1]) / (power[top - 1] + power[top] + power[top + 1]);
                clocks.Add((top + middle) * step);
                for (int n = Math.Max(0, top - 3); n <= Math.Min(top + 3, power.Length - 1); n++) power[n] = 0;
            }
            return clocks;
        }

        // ── Phase ──

        /// <summary>Symbols with a clock, that differ in phase and perhaps in strength.</summary>
        private SignalReport? Phase()
        {
            // At the right moment of the right clock, the strength is most alike.
            Complex[] symbols = [];
            double least = double.MaxValue, clock = 0;
            double[] re = [.. _all.Select(z => z.Real)], im = [.. _all.Select(z => z.Imaginary)];
            foreach (double hz in Clocks([.. _all.Select(Power)], _width * 0.35, _width * 1.3, false))
            {
                double perSymbol = _rate / hz;
                if (_all.Length / perSymbol < 24) continue;
                for (int phase = 0; phase < 16; phase++)
                {
                    double[] a = Sampled(re, perSymbol, phase / 16.0), b = Sampled(im, perSymbol, phase / 16.0);
                    var at = a.Zip(b, (x, y) => new Complex(x, y)).ToArray();
                    double unlike = Unsteadiness(at);
                    if (unlike < least) (least, symbols, clock) = (unlike, at, hz);
                }
            }
            if (least > 0.75) return null;

            // Raised to the power of the number of phases, all symbols are the same.
            (double Turn, double Part) Raised(int times)
            {
                var (hz, part) = Line([.. symbols.Select(z => Complex.FromPolarCoordinates(1, z.Phase * times))]);
                // As a part of a turn per symbol
                return (hz / _rate, part);
            }
            double chance = 6 * Math.Log(symbols.Length) / symbols.Length;
            var two = Raised(2);
            if (two.Part > Math.Max(0.45, chance) && least < 0.5)
                return Say(SignalKind.Bpsk, Sure(two.Part, 0.45, 0.8), two.Turn / 2 * clock,
                    // Too few to be exact about it
                    symbols.Length < 60 ? null : clock);
            // Among a few symbols, chance looks like four phases or eight.
            if (symbols.Length < 60) return null;
            var four = Raised(4);
            if (least > 0.2 && four.Part > Math.Max(0.04, 1.5 * chance)) return Say(SignalKind.Qam, Sure(four.Part, 0.04, 0.1), four.Turn / 4 * clock, clock);
            if (four.Part > Math.Max(0.12, chance))
            {
                bool turned = Math.Abs(four.Turn) > 0.25;
                double turn = turned ? four.Turn - Math.Sign(four.Turn) * 0.5 : four.Turn;
                return Say(turned ? SignalKind.Pi4Qpsk : SignalKind.Qpsk, Sure(four.Part, 0.12, 0.5), turn / 4 * clock, clock);
            }
            var eight = Raised(8);
            if (eight.Part > Math.Max(0.02, 1.5 * chance) && least < 0.2)
                return Say(SignalKind.Psk8, Sure(eight.Part, 0.02, 0.2), eight.Turn / 8 * clock, clock);
            return null;
        }
    }
}
