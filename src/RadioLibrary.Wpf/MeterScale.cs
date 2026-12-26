using System.Globalization;

namespace RadioLibrary;

public enum MeterStyle { Bar, Needle }

/// <summary>What a <see cref="SignalMeter"/> shows of the level while receiving.</summary>
public enum MeterUnit
{
    /// <summary>S1 to S9 in steps of 6 dB, and dB over S9.</summary>
    SUnits,
    Dbm,
    /// <summary>dB over <see cref="SignalMeter.NoiseFloor"/>.</summary>
    Snr,
}

/// <summary>Where values lie on a meter, from 0 at the left to 1 at the right.</summary>
internal static class MeterScale
{
    /// <summary>A mark on the scale. Those without a label are small.</summary>
    internal readonly record struct Tick(double Part, string? Label, bool High = false);

    /// <summary>S9 lies here, so that the usual signals have the room.</summary>
    private const double S9Part = 0.6;

    /// <param name="over">In dB over S9.</param>
    public static double SPart(double over) => Math.Clamp(over <= 0 ? S9Part * (over + 54) / 54 : S9Part + (1 - S9Part) * over / 60, 0, 1);

    public static string SText(double over)
    {
        if (over >= 0.5) return string.Create(CultureInfo.InvariantCulture, $"S9+{over:0}");
        return $"S{(int)Math.Clamp(Math.Floor((over + 54.5) / 6), 0, 9)}";
    }

    public static double LinearPart(double value, double minimum, double maximum) => maximum > minimum ? Math.Clamp((value - minimum) / (maximum - minimum), 0, 1) : 0;

    /// <summary>As on a wattmeter: wide at the low end.</summary>
    public static double PowerPart(double watts, double maximum) => maximum > 0 ? Math.Sqrt(Math.Clamp(watts / maximum, 0, 1)) : 0;

    /// <summary>The reflected part of the voltage, so that infinity has a place.</summary>
    public static double SwrPart(double swr) => double.IsPositiveInfinity(swr) ? 1 : swr <= 1 ? 0 : (swr - 1) / (swr + 1);

    public static IEnumerable<Tick> STicks()
    {
        for (int s = 1; s <= 9; s++) yield return new(SPart((s - 9) * 6), s % 2 == 1 ? s.ToString(CultureInfo.InvariantCulture) : null);
        for (int over = 10; over <= 60; over += 10) yield return new(SPart(over), over % 20 == 0 ? $"+{over}" : null, true);
    }

    public static IEnumerable<Tick> LinearTicks(double minimum, double maximum)
    {
        if (!(maximum > minimum)) yield break;
        double step = Nice((maximum - minimum) / 6), small = step / 2;
        for (double i = Math.Ceiling(minimum / small - 1e-9); i * small <= maximum + small * 1e-6; i++)
            yield return new(LinearPart(i * small, minimum, maximum), i % 2 == 0 ? (i * small).ToString("0.###", CultureInfo.InvariantCulture) : null);
    }

    public static IEnumerable<Tick> PowerTicks(double maximum)
    {
        foreach (double part in new[] { 0, 0.05, 0.1, 0.25, 0.5, 0.75, 1 })
            yield return new(PowerPart(part, 1), part == 0.05 ? null : (part * maximum).ToString("0.##", CultureInfo.InvariantCulture));
    }

    public static IEnumerable<Tick> SwrTicks()
    {
        foreach (var (swr, label) in new (double, string?)[] { (1, "1"), (1.5, "1.5"), (2, "2"), (3, "3"), (5, "5"), (10, null), (double.PositiveInfinity, "\u221e") })
            yield return new(SwrPart(swr), label, swr >= 3);
    }

    private static double Nice(double step)
    {
        double ten = Math.Pow(10, Math.Floor(Math.Log10(step)));
        return (step / ten) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 } * ten;
    }
}

/// <summary>The hand of a meter: quick up, slow down, with a peak that stays for a while.</summary>
internal sealed class MeterMovement
{
    private double _held;       // seconds that the peak has stood still

    /// <summary>From 0 to 1.</summary>
    public double Position { get; private set; }
    public double Peak { get; private set; }

    public void Reset() => (Position, Peak, _held) = (0, 0, 0);

    /// <param name="fall">Of the peak, in scales per second.</param>
    /// <returns>False when nothing moves any more.</returns>
    public bool Advance(double target, double seconds, double attackMs, double releaseMs, double holdMs, double fall)
    {
        double time = target > Position ? attackMs : releaseMs;
        Position += (target - Position) * (time <= 0 ? 1 : 1 - Math.Exp(-seconds * 1000 / time));
        if (Math.Abs(target - Position) < 5e-4) Position = target;

        if (Position >= Peak) (Peak, _held) = (Position, 0);
        else if ((_held += seconds) * 1000 >= holdMs) Peak = Math.Max(Position, Peak - fall * seconds);
        return Position != target || Peak > Position;
    }
}
