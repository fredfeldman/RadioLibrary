using System.Globalization;

namespace RadioLibrary;

/// <summary>What was found in a box of a waterfall: a range of frequencies during some time.</summary>
/// <remarks>All is as exact as the waterfall: to one bin in frequency, and one line in time.</remarks>
public sealed record WaterfallMeasurement
{
    /// <summary>In Hz.</summary>
    public double StartFrequency { get; init; }
    /// <summary>In Hz.</summary>
    public double StopFrequency { get; init; }
    /// <summary>UTC.</summary>
    public DateTime Begin { get; init; }
    /// <summary>UTC.</summary>
    public DateTime End { get; init; }
    public int Lines { get; init; }

    /// <summary>In dB, the strongest bin.</summary>
    public double PeakLevel { get; init; }
    /// <summary>In Hz.</summary>
    public double PeakFrequency { get; init; }
    public DateTime PeakTime { get; init; }
    /// <summary>In dB, the mean power of a bin.</summary>
    public double AverageLevel { get; init; }
    /// <summary>In dB, the noise around it, as <see cref="RfDisplay.NoiseFloor"/>.</summary>
    public double Noise { get; init; }

    /// <summary>Whether something is there that stands out from the noise: 15 dB or more over <see cref="Noise"/>. If not, what follows is null or 0.</summary>
    public bool HasSignal { get; init; }
    /// <summary>In Hz, its middle.</summary>
    public double? Center { get; init; }
    /// <summary>In Hz, about 99 % of its power.</summary>
    public double? Bandwidth { get; init; }
    /// <summary>In Hz per second, how it moves. Null if it was not there long enough.</summary>
    public double? Drift { get; init; }
    /// <summary>The part of the time it is there, from 0 to 1.</summary>
    public double OnTime { get; init; }
    /// <summary>How often it is there. One that lasts all the time is one burst.</summary>
    public int Bursts { get; init; }
    /// <summary>In seconds, the mean length of the bursts that begin and end inside.</summary>
    public double? BurstLength { get; init; }
    /// <summary>In seconds, from one burst to the next, on average.</summary>
    public double? BurstInterval { get; init; }

    public TimeSpan Duration => End - Begin;

    /// <param name="lines">Oldest first.</param>
    internal static WaterfallMeasurement? Of(IReadOnlyList<WaterfallLine> lines, double startHz, double stopHz)
    {
        int count = lines.Count;
        if (count == 0) return null;
        var peaks = new double[count];
        double peak = double.NegativeInfinity, peakHz = double.NaN, noise = 0, power = 0;
        long bins = 0;
        var peakTime = lines[0].Time;
        for (int n = 0; n < count; n++)
        {
            var line = lines[n];
            peaks[n] = double.NegativeInfinity;
            noise += line.Floor / count;
            var (from, to) = line.Range(startHz, stopHz);
            for (int i = from; i < to; i++)
            {
                double v = line[i];
                power += Math.Pow(10, v / 10);
                bins++;
                if (v > peaks[n]) peaks[n] = v;
                if (v > peak) (peak, peakHz, peakTime) = (v, line.Start + (i + 0.5) * line.BinHz, line.Time);
            }
        }
        if (bins == 0) return null;

        // A line stands for the time until the next one.
        double seconds = (lines[^1].Time - lines[0].Time).TotalSeconds, each = count > 1 ? seconds / (count - 1) : 0;
        var result = new WaterfallMeasurement
        {
            StartFrequency = startHz, StopFrequency = stopHz, Begin = lines[0].Time, End = lines[^1].Time.AddSeconds(each), Lines = count,
            PeakLevel = peak, PeakFrequency = peakHz, PeakTime = peakTime, AverageLevel = 10 * Math.Log10(power / bins + 1e-30), Noise = noise,
        };
        double steady = peaks.Order().ElementAt((int)(count * 0.9));
        if (peak - noise < Math.Max(15, NoisePeak(bins))) return result;

        // There, while it is over the middle between the noise and what it usually reaches. A click alone counts too.
        double limit = noise + Math.Max((Math.Max(steady, peak - 10) - noise) / 2, Math.Max(10, NoisePeak(bins / count)));
        var on = peaks.Select(p => p >= limit).ToArray();
        int bursts = 0, whole = 0, first = -1, last = -1, began = -1, begun = 0;
        double lengths = 0;
        for (int n = 0; n < count; n++)
        {
            if (on[n] && (n == 0 || !on[n - 1]))
            {
                bursts++;
                began = n;
                // One that was there before the box did not begin here.
                if (n > 0) (first, last, begun) = (first < 0 ? n : first, n, begun + 1);
            }
            if (!on[n] && n > 0 && on[n - 1] && began > 0)
            {
                whole++;
                lengths += (lines[n].Time - lines[began].Time).TotalSeconds;
            }
        }

        // The mean spectrum while it is there. All lines are laid on the bins of one of them.
        var model = lines[Array.IndexOf(on, true)];
        var (low, high) = model.Range(startHz, stopHz);
        var mean = new double[Math.Max(1, high - low)];
        double least = Math.Pow(10, (noise + 10) / 10);
        double n0 = 0, st = 0, sf = 0, stt = 0, stf = 0;
        for (int n = 0; n < count; n++)
        {
            if (!on[n]) continue;
            var line = lines[n];
            var (from, to) = line.Range(startHz, stopHz);
            double sum = 0, moment = 0;
            for (int i = from; i < to; i++)
            {
                double p = Math.Pow(10, line[i] / 10), hz = line.Start + (i + 0.5) * line.BinHz;
                int at = (int)Math.Floor((hz - model.Start) / model.BinHz) - low;
                if (at >= 0 && at < mean.Length) mean[at] += p;
                if (p < least) continue;
                sum += p;
                moment += p * hz;
            }
            if (sum == 0) continue;
            double t = (line.Time - lines[0].Time).TotalSeconds, f = moment / sum - startHz;
            n0++; st += t; sf += f; stt += t * t; stf += t * f;
        }
        int onLines = on.Count(o => o);
        double top = mean.Max() / onLines, over = Math.Max(least, top / 1000), total = 0, center = 0;
        for (int i = 0; i < mean.Length; i++)
        {
            mean[i] = mean[i] / onLines >= over ? mean[i] : 0;
            total += mean[i];
            center += mean[i] * (model.Start + (low + i + 0.5) * model.BinHz);
        }
        int left = 0, right = mean.Length - 1;
        for (double cut = mean[left]; left < right && cut < total * 0.005; cut += mean[left]) left++;
        for (double cut = mean[right]; right > left && cut < total * 0.005; cut += mean[right]) right--;

        double spread = n0 * stt - st * st;
        return result with
        {
            HasSignal = true, Center = total > 0 ? center / total : peakHz, Bandwidth = (right - left + 1) * model.BinHz,
            Drift = n0 >= 3 && spread > 0 ? (n0 * stf - st * sf) / spread : null,
            OnTime = (double)onLines / count, Bursts = bursts, BurstLength = whole > 0 ? lengths / whole : null,
            BurstInterval = begun > 1 ? (lines[last].Time - lines[first].Time).TotalSeconds / (begun - 1) : null,
        };
    }

    /// <summary>In dB over its lower quarter, what the strongest of so many bins of noise stays below. The more there are, the higher one of them reaches.</summary>
    /// <remarks>The power of a bin follows the exponential distribution. One box in as many as it has bins goes beyond this.</remarks>
    private static double NoisePeak(long bins) => 5.4 + 10 * Math.Log10(2 * Math.Log(Math.Max(bins, 2)));

    private static string Hz(double hz)
    {
        var unit = SpectrumMath.UnitFor(hz);
        return SpectrumMath.Format(hz, SpectrumMath.NiceStep(Math.Max(Math.Abs(hz), 1e-3) / 200), unit) + " " + SpectrumMath.Name(unit);
    }

    private static string Time(double seconds) => seconds < 1 ? (seconds * 1000).ToString("0", CultureInfo.InvariantCulture) + " ms"
        : seconds.ToString(seconds < 100 ? "0.00" : "0", CultureInfo.InvariantCulture) + " s";

    /// <summary>For a readout, some lines of text.</summary>
    public string Describe(string levelUnit = "dB", double frequencyOffset = 0)
    {
        string Db(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        string Place(double hz)
        {
            var unit = SpectrumMath.UnitFor(hz + frequencyOffset);
            return SpectrumMath.Format(hz + frequencyOffset, SpectrumMath.NiceStep((StopFrequency - StartFrequency) / 500), unit) + " " + SpectrumMath.Name(unit);
        }
        var text = new List<string>
        {
            $"{Hz(StopFrequency - StartFrequency)} × {Time(Duration.TotalSeconds)}",
            $"Peak {Db(PeakLevel)} {levelUnit}, {Db(PeakLevel - Noise)} dB over noise",
        };
        if (!HasSignal) text.Add("No signal");
        else
        {
            text.Add($"Middle {Place(Center!.Value)}, width {Hz(Bandwidth!.Value)}");
            if (Bursts > 1 || OnTime < 0.99)
                text.Add($"{Bursts} {(Bursts == 1 ? "burst" : "bursts")}, on {OnTime * 100:0} %"
                    + (BurstLength is { } length ? ", " + Time(length) + " long" : "") + (BurstInterval is { } interval ? ", every " + Time(interval) : ""));
            // Less than a bin in all that time is no movement.
            if (Drift is { } drift && Math.Abs(drift) * Duration.TotalSeconds > Bandwidth!.Value * 0.1) text.Add($"Drift {(drift < 0 ? "-" : "+")}{Hz(Math.Abs(drift))}/s");
        }
        return string.Join("\n", text);
    }
}
