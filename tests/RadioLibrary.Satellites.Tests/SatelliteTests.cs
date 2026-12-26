using RadioLibrary.Satellites;

namespace RadioLibrary.Satellites.Tests;

public class SatelliteTests
{
    private const string Five = "1 00005U 58002B   00179.78495062  .00000023  00000-0  28098-4 0  4753\n2 00005  34.2682 348.7242 1859667 331.7664  19.3264 10.82419157413667";
    private static readonly DateTime Start = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Place Home = new(52.2, 5.1, 10);

    /// <summary>An orbit like that of the ISS.</summary>
    private static readonly Satellite Low = Satellite.FromElements("LOW", Start, 51.64, 100, 0.0005, 80, 20, 15.5, 1e-4, 99999);

    [Fact]
    public void Agrees_with_the_published_check_values()
    {
        // From "Revisiting Spacetrack Report #3" by Vallado and others
        var five = Satellite.Parse(Five).Single();
        Assert.Equal(("00005", 5), (five.Name, five.Number));
        foreach (var (minutes, x, y, z, vx, vy, vz) in new[] {
            (0.0, 7022.46529266, -1400.08296755, 0.03995155, 1.893841015, 6.405893759, 4.534807250),
            (360.0, -7154.03120202, -3783.17682504, -3536.19412294, 4.741887409, -4.151817765, -2.093935425) })
        {
            var s = five.At(five.Epoch.AddMinutes(minutes));
            Assert.InRange(Math.Sqrt(Math.Pow(s.X - x, 2) + Math.Pow(s.Y - y, 2) + Math.Pow(s.Z - z, 2)), 0, 0.05);
            Assert.InRange(Math.Sqrt(Math.Pow(s.Vx - vx, 2) + Math.Pow(s.Vy - vy, 2) + Math.Pow(s.Vz - vz, 2)), 0, 1e-4);
        }
    }

    [Fact]
    public void The_earth_turns()
    {
        // From the book of Vallado, example 3-5: 20 August 1992, 12:14 UT1
        Assert.Equal(152.578787810, Satellite.Turned(new(1992, 8, 20, 12, 14, 0, DateTimeKind.Utc)) * 180 / Math.PI, 5);
    }

    [Fact]
    public void Right_above_is_right_above()
    {
        for (int n = 0; n < 200; n++)
        {
            var time = Start.AddMinutes(17 * n);
            var below = Low.Below(time);
            var look = Low.LookFrom(below with { Altitude = 0 }, time);
            Assert.Equal(90, look.Elevation, 0.01);
            Assert.Equal(below.Altitude / 1000, look.Range, 0.001);
            Assert.InRange(look.Range, 380, 450);
            Assert.InRange(Math.Abs(below.Latitude), 0, 51.9);
        }
    }

    [Fact]
    public void Directions_and_speed()
    {
        var time = Start.AddHours(3);
        var below = Low.Below(time);
        // From the south of it, it is in the north; from the west, in the east.
        Assert.InRange(Math.Abs(Low.LookFrom(new(below.Latitude - 3, below.Longitude), time).Azimuth - 180), 179, 180);
        Assert.Equal(90, Low.LookFrom(new(below.Latitude, below.Longitude - 3), time).Azimuth, 3.0);
        // The speed is how the range changes.
        for (int n = 0; n < 100; n++)
        {
            var at = Start.AddMinutes(n * 7);
            double change = (Low.LookFrom(Home, at.AddSeconds(0.5)).Range - Low.LookFrom(Home, at.AddSeconds(-0.5)).Range) / 1;
            Assert.Equal(change, Low.LookFrom(Home, at).RangeRate, 0.001);
        }
    }

    [Theory]
    [InlineData(52.2, 5.1)]
    [InlineData(-33.9, 151.2)]
    [InlineData(0, -80)]
    [InlineData(69.9, 20)]
    public void Finds_every_pass(double latitude, double longitude)
    {
        var place = new Place(latitude, longitude);
        var passes = Low.Passes(place, Start, TimeSpan.FromDays(5)).ToArray();
        // Second by second there are the same.
        var slow = new List<(DateTime Rise, double Top)>();
        bool up = false;
        for (int s = 0; s <= 5 * 86400; s += 2)
        {
            var look = Low.LookFrom(place, Start.AddSeconds(s));
            if (look.IsUp && !up) slow.Add((look.Time, look.Elevation));
            if (look.IsUp) slow[^1] = (slow[^1].Rise, Math.Max(slow[^1].Top, look.Elevation));
            up = look.IsUp;
        }
        // One that lasts less than two seconds may be missed by the slow way.
        passes = [.. passes.Where(p => p.Duration.TotalSeconds > 2 || slow.Any(s => Math.Abs((s.Rise - p.Rise.Time).TotalSeconds) < 3))];
        Assert.Equal(slow.Count, passes.Length);
        for (int n = 0; n < passes.Length; n++)
        {
            Assert.InRange((slow[n].Rise - passes[n].Rise.Time).TotalSeconds, -0.1, 2.1);
            Assert.Equal(slow[n].Top, passes[n].MaxElevation, 0.6);
            Assert.True(passes[n].Rise.Time <= passes[n].Top.Time && passes[n].Top.Time <= passes[n].Set.Time);
            if (n > 0) Assert.Equal(0, passes[n].Rise.Elevation, 0.01);
        }
        Assert.All(Low.Passes(place, Start, TimeSpan.FromDays(5), 20), p => Assert.True(p.MaxElevation >= 20));
    }

    [Fact]
    public void Those_that_stand_still_are_always_or_never_up()
    {
        var still = Satellite.FromElements("STILL", Start, 0.05, 0, 0.0002, 0, 0, 1.00273);
        double under = still.Below(Start).Longitude;
        var pass = Assert.Single(still.Passes(new(40, under), Start, TimeSpan.FromDays(2)));
        Assert.Equal((Start, TimeSpan.FromDays(2)), (pass.Rise.Time, pass.Duration));
        Assert.Equal(180, pass.Top.Azimuth, 1.0);
        Assert.Empty(still.Passes(new(40, under + 180), Start, TimeSpan.FromDays(2)));
        Assert.Equal(35_786, still.Below(Start).Altitude / 1000, 50.0);
    }

    [Fact]
    public void Doppler()
    {
        var pass = Low.Passes(Home, Start, TimeSpan.FromDays(1)).MaxBy(p => p.MaxElevation)!;
        // It comes nearer first, and at the top it is neither.
        Assert.InRange(pass.Rise.Receive(145.8e6) - 145.8e6, 3000, 3600);
        Assert.InRange(pass.Set.Receive(145.8e6) - 145.8e6, -3600, -3000);
        Assert.Equal(145.8e6, pass.Top.Receive(145.8e6), 200.0);
        Assert.True(pass.Rise.Transmit(435e6) < 435e6);

        var linear = new Transponder("Linear", 145.9e6, 145.95e6, 435.1e6, 435.15e6, true);
        Assert.Equal((435.15e6, 435.1e6), (linear.UplinkFor(145.9e6), linear.UplinkFor(145.95e6)));
        Assert.Equal(145.92e6, linear.DownlinkFor(linear.UplinkFor(145.92e6)), 0.01);
        Assert.Equal(145.8e6, new Transponder("FM", 145.8e6, 145.8e6, 437.8e6, 437.8e6).DownlinkFor(437.8e6), 0.01);
        // What is sent there comes back where the receiver is.
        foreach (var look in new[] { pass.Rise, pass.Top, pass.Set })
        {
            double send = linear.TransmitFor(145.93e6, look), arrives = send * (1 - look.RangeRate / 299_792.458);
            Assert.Equal(145.93e6, look.Receive(linear.DownlinkFor(arrives)), 0.01);
        }
    }

    [Fact]
    public void Elements_from_files()
    {
        string two = "ISS (ZARYA)             \r\n" + Five.Replace("\n", "\r\n") + "\r\n\r\n0 OTHER\r\n" + Five;
        Assert.Equal(["ISS (ZARYA)", "OTHER"], Satellite.Parse(two).Select(s => s.Name));
        Assert.Throws<FormatException>(() => Satellite.Parse(Five.Replace("34.2682", "34.2683")));
        Assert.Throws<FormatException>(() => Satellite.Parse("<html>Not found</html>"));
        Assert.Throws<FormatException>(() => Satellite.Parse(""));
        Assert.Throws<FormatException>(() => Satellite.Parse("[1,"));
        Assert.Throws<FormatException>(() => Satellite.Parse("[{}]"));

        // The same as JSON
        var five = Satellite.Parse(Five)[0];
        var json = Satellite.Parse("""
            [{"OBJECT_NAME":"VANGUARD 1","OBJECT_ID":"1958-002B","EPOCH":"2000-06-27T18:50:19.733568","MEAN_MOTION":10.82419157,"ECCENTRICITY":0.1859667,"INCLINATION":34.2682,
            "RA_OF_ASC_NODE":348.7242,"ARG_OF_PERICENTER":331.7664,"MEAN_ANOMALY":"19.3264","NORAD_CAT_ID":123456,"BSTAR":2.8098e-5,"MEAN_MOTION_DOT":2.3e-7}]
            """)[0];
        Assert.Equal(("VANGUARD 1", 123456), (json.Name, json.Number));
        Assert.InRange((json.Epoch - five.Epoch).TotalMilliseconds, -1, 1);
        var (a, b) = (five.LookFrom(Home, five.Epoch.AddDays(2)), json.LookFrom(Home, five.Epoch.AddDays(2)));
        Assert.Equal(a.Range, b.Range, 0.05);
        Assert.Equal(a.Azimuth, b.Azimuth, 0.01);
    }

    [Fact]
    public void What_comes_down_says_so()
    {
        var falling = Satellite.FromElements("FALLING", Start, 51.6, 0, 0.001, 0, 0, 16.4, 0.01);
        Assert.Throws<InvalidOperationException>(() => falling.LookFrom(Home, Start.AddDays(60)));
        Assert.True(falling.Passes(Home, Start, TimeSpan.FromDays(60)).Count() < 400);
        Assert.Throws<FormatException>(() => Satellite.FromElements("", Start, 200, 0, 0, 0, 0, 15));
    }

    [Fact]
    public void Locators()
    {
        Assert.Equal("JO22nf", new Place(52.23, 5.12).Locator);
        Assert.Equal("FN31pr", new Place(41.714775, -72.727260).Locator);
        var place = Place.FromLocator("fn31PR");
        Assert.Equal(41.729, place.Latitude, 3);
        Assert.Equal(-72.708, place.Longitude, 3);
        Assert.Equal((52.5, 5), (Place.FromLocator("JO22").Latitude, Place.FromLocator("JO22").Longitude));
        foreach (string locator in new[] { "AA00aa", "RR99xx", "JJ00aa", "IO91wm" }) Assert.Equal(locator, Place.FromLocator(locator).Locator);
        Assert.Equal(6, new Place(90, 180).Locator.Length);
        foreach (string wrong in new[] { "", "J", "JO2", "ZZ22", "JO22zz", "JOAA" }) Assert.Throws<FormatException>(() => Place.FromLocator(wrong));
    }

    [Fact]
    public void Rotators_do_not_turn_back_in_the_middle()
    {
        int crossing = 0;
        // From the north of its orbit it never crosses north.
        var place = new Place(35, 139);
        foreach (var pass in Low.Passes(place, Start, TimeSpan.FromDays(5)))
        {
            var track = Low.Track(place, pass, 200);
            Assert.Equal((pass.Rise.Time, pass.Set.Time), (track[0].Time, track[^1].Time));
            bool crosses = track.Zip(track.Skip(1)).Any(p => Math.Abs(p.First.Azimuth - p.Second.Azimuth) > 180);
            if (crosses) crossing++;
            Assert.Equal(!crosses, RotatorPlan.For(track).IsWhole);
            foreach (var (low, high, top) in new[] { (0.0, 450.0, 90.0), (-180, 540, 90), (0, 360, 180) })
            {
                var plan = RotatorPlan.For(track, low, high, top);
                if (!plan.IsWhole) { Assert.True(crosses); continue; }
                Assert.Equal(crosses && top == 180, plan.IsFlipped);
                (double Azimuth, double Elevation)? before = null;
                foreach (var look in track)
                {
                    var (azimuth, elevation) = plan.Point(look);
                    Assert.InRange(azimuth, low - 1e-6, high + 1e-6);
                    Assert.InRange(elevation, 0, top);
                    // The same direction in the sky
                    double Cos(double az, double el) => Math.Cos((az - look.Azimuth) * Math.PI / 180) * Math.Cos(el * Math.PI / 180) * Math.Cos(look.Elevation * Math.PI / 180) + Math.Sin(el * Math.PI / 180) * Math.Sin(Math.Max(0, look.Elevation) * Math.PI / 180);
                    Assert.Equal(1, Cos(azimuth, elevation), 6);
                    if (before is { } b && pass.MaxElevation < 80) Assert.InRange(Math.Abs(azimuth - b.Azimuth), 0, 30);
                    before = (azimuth, elevation);
                }
            }
        }
        Assert.True(crossing > 3);
    }
}
