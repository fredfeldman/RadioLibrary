namespace RadioLibrary.Satellites;

/// <summary>How a rotator follows a pass without having to turn all the way back in the middle of it.</summary>
/// <remarks>
/// Most stop at north. When a pass goes across it, there are two ways: begin beyond 360° or below 0° if the rotator can turn that
/// far, or tilt over the top, with the azimuth on the other side and the elevation from 90 to 180°.
/// </remarks>
public sealed class RotatorPlan
{
    private readonly double _turn;
    private readonly double _low, _high, _top;

    private RotatorPlan(double turn, bool flips, bool isWhole, double low, double high, double top) =>
        (_turn, IsFlipped, IsWhole, _low, _high, _top) = (turn, flips, isWhole, low, high, top);

    /// <summary>It goes over the top.</summary>
    public bool IsFlipped { get; }

    /// <summary>False if it has to turn back during the pass all the same, and loses a minute.</summary>
    public bool IsWhole { get; }

    /// <param name="track">The pass, from <see cref="Satellite.Track"/>.</param>
    /// <param name="minAzimuth">In degrees, how far the rotator can turn: 0, or -180.</param>
    /// <param name="maxAzimuth">In degrees: 360, 450 or 180.</param>
    /// <param name="maxElevation">In degrees: 90, or 180 if it can go over the top.</param>
    public static RotatorPlan For(IReadOnlyList<Look> track, double minAzimuth = 0, double maxAzimuth = 360, double maxElevation = 90)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (!(maxAzimuth - minAzimuth >= 360)) throw new ArgumentOutOfRangeException(nameof(maxAzimuth), "The rotator must reach all directions.");
        foreach (bool flips in maxElevation >= 180 ? new[] { false, true } : [false])
        {
            // One after the other, without the jump at north
            double least = 0, most = 0, now = 0, last = double.NaN;
            foreach (var look in track)
            {
                double azimuth = (look.Azimuth + (flips ? 180 : 0)) % 360;
                now = double.IsNaN(last) ? azimuth : now + Around(azimuth - last);
                if (double.IsNaN(last)) least = most = now;
                (last, least, most) = (azimuth, Math.Min(least, now), Math.Max(most, now));
            }
            foreach (int turn in new[] { 0, 360, -360 })
                if (least + turn >= minAzimuth && most + turn <= maxAzimuth)
                    return new((least + most) / 2 + turn, flips, true, minAzimuth, maxAzimuth, maxElevation);
        }
        return new((minAzimuth + maxAzimuth) / 2, false, false, minAzimuth, maxAzimuth, maxElevation);
    }

    private static double Around(double degrees) => degrees - 360 * Math.Round(degrees / 360);

    /// <summary>What to tell the rotator, in degrees. Below the horizon it stays at 0.</summary>
    public (double Azimuth, double Elevation) Point(Look look)
    {
        ArgumentNullException.ThrowIfNull(look);
        double azimuth = _turn + Around(look.Azimuth + (IsFlipped ? 180 : 0) - _turn), elevation = Math.Clamp(look.Elevation, 0, 90);
        // Only without a plan, or before and after the pass
        if (azimuth < _low) azimuth += 360;
        if (azimuth > _high) azimuth -= 360;
        return (azimuth, Math.Min(_top, IsFlipped ? 180 - elevation : elevation));
    }
}
