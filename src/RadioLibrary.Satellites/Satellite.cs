using System.Globalization;
using System.Text.Json;
using SGPdotNET.Propagation;
using SGPdotNET.TLE;

namespace RadioLibrary.Satellites;

/// <summary>A satellite and its orbit.</summary>
/// <remarks>
/// The elements of an orbit get old: for low ones take new ones every few days. https://celestrak.org has them, and asks to fetch a
/// list no more than once in two hours. It may be used from any thread.
/// </remarks>
public sealed class Satellite
{
    private const double DegreesPerRadian = 180 / Math.PI;

    private readonly Sgp4 _orbit;
    private readonly double _turnsPerDay;

    private Satellite(string name, string line1, string line2)
    {
        try
        {
            var tle = new Tle(name, line1, line2);
            _orbit = new(tle);
            (Name, Number, Epoch, _turnsPerDay) = (name, (int)tle.NoradNumber, DateTime.SpecifyKind(tle.Epoch, DateTimeKind.Utc), tle.MeanMotionRevPerDay);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { throw new FormatException($"The elements of {(name == "" ? "the satellite" : name)} make no sense: {e.Message}", e); }
    }

    public string Name { get; }

    /// <summary>The number in the catalogue: 25544 is the ISS.</summary>
    public int Number { get; }

    /// <summary>When the elements were right. The error grows with the time from there.</summary>
    public DateTime Epoch { get; }

    /// <summary>How long it takes once around.</summary>
    public TimeSpan Period => TimeSpan.FromDays(1 / _turnsPerDay);

    public override string ToString() => Name;

    // ── Elements ──

    /// <summary>Reads a list of satellites: two lines each, with or without a name before them, or JSON as CelesTrak has it.</summary>
    /// <exception cref="FormatException">There is none in it, or one makes no sense.</exception>
    public static IReadOnlyList<Satellite> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var satellites = text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t') is ['[' or '{', ..] json ? FromJson(json) : FromLines(text);
        return satellites.Count > 0 ? satellites : throw new FormatException("There are no satellites in this.");
    }

    private static List<Satellite> FromLines(string text)
    {
        var satellites = new List<Satellite>();
        string name = "", first = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.Length == 0) continue;
            if (line.StartsWith("1 ", StringComparison.Ordinal) && line.Length >= 68) first = line;
            else if (line.StartsWith("2 ", StringComparison.Ordinal) && line.Length >= 68 && first != "")
            {
                foreach (string one in new[] { first, line })
                    if (one.Length >= 69 && Sum(one) != one[68] - '0') throw new FormatException($"The check digit is wrong, so this line is damaged: {one}");
                if (first[2..7] != line[2..7]) throw new FormatException($"These two lines are not of the same satellite: {first[2..7]} and {line[2..7]}.");
                satellites.Add(new(name == "" ? first[2..7].Trim() : name, Whole(first), Whole(line)));
                (name, first) = ("", "");
            }
            // Some write a 0 before the name.
            else name = (line.StartsWith("0 ", StringComparison.Ordinal) ? line[2..] : line).Trim();
        }
        return satellites;
    }

    private static string Whole(string line) => line[..68] + Sum(line);

    /// <summary>Digits count as they are, and a minus as 1.</summary>
    private static int Sum(string line) => line[..68].Sum(c => char.IsAsciiDigit(c) ? c - '0' : c == '-' ? 1 : 0) % 10;

    private static List<Satellite> FromJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            return [.. (root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root]).Select(o =>
            {
                // Some write numbers as text.
                double Of(string key) => o.TryGetProperty(key, out var v)
                    ? v.ValueKind == JsonValueKind.String ? double.Parse(v.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture) : v.GetDouble() : throw new FormatException($"There is no {key}.");
                string Text(string key) => o.TryGetProperty(key, out var v) ? v.ToString() : "";
                return FromElements(Text("OBJECT_NAME"), DateTime.Parse(Text("EPOCH"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                    Of("INCLINATION"), Of("RA_OF_ASC_NODE"), Of("ECCENTRICITY"), Of("ARG_OF_PERICENTER"), Of("MEAN_ANOMALY"), Of("MEAN_MOTION"),
                    o.TryGetProperty("BSTAR", out _) ? Of("BSTAR") : 0, (int)Of("NORAD_CAT_ID"));
            })];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new FormatException("This is no list of satellites: " + e.Message, e); }
    }

    /// <summary>Makes a satellite from single elements, all angles in degrees.</summary>
    /// <param name="epoch">When they are right, in UTC.</param>
    /// <param name="node">The right ascension of the ascending node.</param>
    /// <param name="turnsPerDay">The mean motion.</param>
    /// <param name="drag">B*, in 1 / earth radii.</param>
    public static Satellite FromElements(string name, DateTime epoch, double inclination, double node, double eccentricity, double perigee, double anomaly, double turnsPerDay, double drag = 0, int number = 0)
    {
        ArgumentNullException.ThrowIfNull(name);
        epoch = epoch.ToUniversalTime();
        if (!(inclination is >= 0 and <= 180) || !(eccentricity is >= 0 and < 1) || !(turnsPerDay is > 0 and < 18) || !double.IsFinite(node + perigee + anomaly) || !(Math.Abs(drag) < 1) || number < 0
            || epoch.Year is < 1957 or > 2056) throw new FormatException($"The elements of {name} make no sense.");
        double day = (epoch - new DateTime(epoch.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalDays + 1;
        // The lines have no room for numbers over 99999, and nothing here needs them there.
        string line1 = FormattableString.Invariant($"1 {number % 100000:00000}U 57001A   {epoch.Year % 100:00}{day:000.00000000}  .00000000  00000-0 {Drag(drag)} 0  999");
        string line2 = FormattableString.Invariant($"2 {number % 100000:00000} {inclination,8:0.0000} {Turn(node),8:0.0000} {Math.Min(9999999, Math.Round(eccentricity * 1e7)):0000000} {Turn(perigee),8:0.0000} {Turn(anomaly),8:0.0000} {turnsPerDay,11:0.00000000}    0");
        return new Satellite(name == "" ? number.ToString(CultureInfo.InvariantCulture) : name, Whole(line1), Whole(line2), number);

        // 359.99999 would be rounded to 360.
        static double Turn(double degrees) => Math.Round((degrees % 360 + 360) % 360, 4) % 360;
    }

    private Satellite(string name, string line1, string line2, int number) : this(name, line1, line2) => Number = number;

    /// <summary>With the point left out: " 12345-3" is 0.12345e-3.</summary>
    private static string Drag(double value)
    {
        if (Math.Abs(value) < 1e-14) return " 00000-0";
        int exponent = (int)Math.Floor(Math.Log10(Math.Abs(value))) + 1;
        long digits = (long)Math.Round(Math.Abs(value) / Math.Pow(10, exponent) * 1e5);
        if (digits == 100000) (digits, exponent) = (10000, exponent + 1);
        if (exponent < -9) return " 00000-0";
        return FormattableString.Invariant($"{(value < 0 ? '-' : ' ')}{digits:00000}{(exponent > 0 ? '+' : '-')}{Math.Abs(exponent)}");
    }

    // ── Where it is ──

    /// <summary>In km and km/s, in a frame that stands still while the earth turns.</summary>
    internal (double X, double Y, double Z, double Vx, double Vy, double Vz) At(DateTime utc)
    {
        try
        {
            var p = _orbit.FindPosition((utc.ToUniversalTime() - Epoch).TotalMinutes);
            return (p.Position.X, p.Position.Y, p.Position.Z, p.Velocity.X, p.Velocity.Y, p.Velocity.Z);
        }
        catch (Exception e) when (e.GetType().Namespace?.StartsWith("SGPdotNET", StringComparison.Ordinal) == true)
        {
            throw new InvalidOperationException($"{Name} has come down by then, or its elements are too old.", e);
        }
    }

    /// <summary>In radians, how far the earth has turned.</summary>
    internal static double Turned(DateTime utc)
    {
        // By Vallado, from days since noon of 1 January 2000
        double days = (utc.ToUniversalTime() - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays, t = days / 36525;
        double seconds = 67310.54841 + (876600.0 * 3600 + 8640184.812866) * t + 0.093104 * t * t - 6.2e-6 * t * t * t;
        double turn = seconds % 86400 / 86400 * 2 * Math.PI;
        return turn < 0 ? turn + 2 * Math.PI : turn;
    }

    /// <summary>Where it is, seen from a place.</summary>
    /// <exception cref="InvalidOperationException">It has come down by then.</exception>
    public Look LookFrom(Place place, DateTime utc)
    {
        if (!place.IsValid) throw new ArgumentOutOfRangeException(nameof(place));
        utc = utc.ToUniversalTime();
        var s = At(utc);
        double latitude = place.Latitude / DegreesPerRadian, angle = Turned(utc) + place.Longitude / DegreesPerRadian;
        var (sinLat, cosLat) = Math.SinCos(latitude);
        var (sin, cos) = Math.SinCos(angle);
        // The earth is a little flat.
        double n = Place.Radius / Math.Sqrt(1 - Place.Squared * sinLat * sinLat), high = place.Altitude / 1000, r = (n + high) * cosLat;
        double x = r * cos, y = r * sin, z = (n * (1 - Place.Squared) + high) * sinLat;
        const double turning = 7.2921150e-5;
        double dx = s.X - x, dy = s.Y - y, dz = s.Z - z, vx = s.Vx + turning * y, vy = s.Vy - turning * x, vz = s.Vz;
        double range = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        double south = sinLat * cos * dx + sinLat * sin * dy - cosLat * dz, east = -sin * dx + cos * dy, up = cosLat * cos * dx + cosLat * sin * dy + sinLat * dz;
        double azimuth = Math.Atan2(east, -south) * DegreesPerRadian;
        return new(utc, azimuth < 0 ? azimuth + 360 : azimuth, Math.Asin(Math.Clamp(up / range, -1, 1)) * DegreesPerRadian, range, (dx * vx + dy * vy + dz * vz) / range);
    }

    /// <summary>The place that it is right above. Its altitude is that of the satellite, in m.</summary>
    /// <exception cref="InvalidOperationException">It has come down by then.</exception>
    public Place Below(DateTime utc)
    {
        var s = At(utc);
        double r = Math.Sqrt(s.X * s.X + s.Y * s.Y), latitude = Math.Atan2(s.Z, r), n = 0;
        for (int k = 0; k < 6; k++)
        {
            double sin = Math.Sin(latitude);
            n = Place.Radius / Math.Sqrt(1 - Place.Squared * sin * sin);
            latitude = Math.Atan2(s.Z + n * Place.Squared * sin, r);
        }
        double longitude = (Math.Atan2(s.Y, s.X) - Turned(utc)) * DegreesPerRadian;
        longitude = ((longitude + 180) % 360 + 360) % 360 - 180;
        // This way it is right above the poles too.
        double high = r * Math.Cos(latitude) + s.Z * Math.Sin(latitude) - n * (1 - Place.Squared * Math.Sin(latitude) * Math.Sin(latitude));
        return new(latitude * DegreesPerRadian, longitude, high * 1000);
    }

    // ── Passes ──

    /// <summary>The passes over a place, in order. One that never sets is a single long one.</summary>
    /// <param name="minElevation">In degrees, how high it must come at least to count. Rise and set are at the horizon all the same.</param>
    /// <remarks>It ends early when the satellite comes down. Take them one by one, as with <c>First()</c>, and the rest is not computed.</remarks>
    public IEnumerable<Pass> Passes(Place place, DateTime from, TimeSpan during, double minElevation = 0)
    {
        if (!place.IsValid) throw new ArgumentOutOfRangeException(nameof(place));
        return Search(place, from.ToUniversalTime(), from.ToUniversalTime() + during, minElevation);
    }

    private IEnumerable<Pass> Search(Place place, DateTime from, DateTime to, double minElevation)
    {
        // Low ones are up for some minutes. In a step they come not much further than 6 degrees around.
        var step = TimeSpan.FromSeconds(Math.Clamp(Period.TotalSeconds / 60, 20, 600));
        if (Try(from) is not { } start) yield break;
        Look? rise = start.IsUp ? start : null, top = start;
        Look? older = null;
        var last = start;
        while (last.Time < to)
        {
            var next = Try(last.Time + step < to ? last.Time + step : to);
            if (next is null) break;
            // It was highest within the last two steps.
            Look? highest = older is not null && last.Elevation >= older.Elevation && last.Elevation >= next.Elevation ? Highest(older.Time, next.Time) : null;
            if (rise is null && next.IsUp) (rise, top) = (Edge(last.Time, next.Time), next);
            // A low pass may lie wholly between two steps.
            else if (rise is null && highest is { IsUp: true } && !last.IsUp)
            {
                if (highest.Elevation >= minElevation) yield return new(Name, Edge(older!.Time, highest.Time), highest, Edge(highest.Time, next.Time));
            }
            if (rise is not null)
            {
                foreach (var one in new[] { last, highest, next }) if (one is { IsUp: true } && one.Elevation > top.Elevation && one.Time >= rise.Time) top = one;
                bool down = !next.IsUp;
                if (down || next.Time >= to)
                {
                    var set = down ? Edge(last.IsUp ? last.Time : top.Time, next.Time) : next;
                    // One that is only just cut by the beginning or end has its highest there.
                    if (rise.Elevation > top.Elevation) top = rise;
                    if (set.Elevation > top.Elevation) top = set;
                    if (top.Elevation >= minElevation) yield return new(Name, rise, top, set);
                    (rise, top) = (null, next);
                }
            }
            (older, last) = (last, next);
        }

        Look? Try(DateTime at)
        {
            try { return LookFrom(place, at); }
            catch (InvalidOperationException) { return null; }
        }

        // It is over the horizon at just one of the two.
        Look Edge(DateTime a, DateTime b)
        {
            bool up = LookFrom(place, a).IsUp;
            while (b - a > TimeSpan.FromMilliseconds(20))
            {
                var middle = a + (b - a) / 2;
                if (LookFrom(place, middle).IsUp == up) a = middle; else b = middle;
            }
            return LookFrom(place, a);
        }

        Look Highest(DateTime a, DateTime b)
        {
            while (b - a > TimeSpan.FromMilliseconds(50))
            {
                DateTime c = a + (b - a) * 0.4, d = a + (b - a) * 0.6;
                if (LookFrom(place, c).Elevation > LookFrom(place, d).Elevation) b = d; else a = c;
            }
            return LookFrom(place, a + (b - a) / 2);
        }
    }

    /// <summary>The way over the sky during a pass.</summary>
    public IReadOnlyList<Look> Track(Place place, Pass pass, int points = 60)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentOutOfRangeException.ThrowIfLessThan(points, 2);
        return [.. Enumerable.Range(0, points).Select(n => LookFrom(place, pass.Rise.Time + pass.Duration * ((double)n / (points - 1))))];
    }
}
