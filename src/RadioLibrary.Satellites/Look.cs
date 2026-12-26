namespace RadioLibrary.Satellites;

/// <summary>Where a satellite is at one moment, seen from a place.</summary>
/// <param name="Azimuth">In degrees from north, by east: 0 to 360.</param>
/// <param name="Elevation">In degrees from the horizon. Below 0 it cannot be heard. The air bends it up a little, which is left out.</param>
/// <param name="Range">In km.</param>
/// <param name="RangeRate">In km/s. It is negative while the satellite comes nearer.</param>
public sealed record Look(DateTime Time, double Azimuth, double Elevation, double Range, double RangeRate)
{
    private const double Light = 299_792.458;

    public bool IsUp => Elevation > 0;

    /// <summary>In Hz, where to receive what the satellite sends.</summary>
    /// <param name="downlink">In Hz, what it sends on.</param>
    public double Receive(double downlink) => downlink * (1 - RangeRate / Light);

    /// <summary>In Hz, where to transmit so that the satellite receives it on its uplink.</summary>
    public double Transmit(double uplink) => uplink / (1 - RangeRate / Light);
}

/// <summary>The time in which a satellite is over the horizon.</summary>
/// <param name="Rise">When it comes up, or where the search began if it was up already.</param>
/// <param name="Top">When it is highest.</param>
/// <param name="Set">When it goes down, or where the search ended.</param>
public sealed record Pass(string Name, Look Rise, Look Top, Look Set)
{
    public TimeSpan Duration => Set.Time - Rise.Time;

    /// <summary>In degrees. From 10 it is easily heard, and from 30 it is a good one.</summary>
    public double MaxElevation => Top.Elevation;
}
