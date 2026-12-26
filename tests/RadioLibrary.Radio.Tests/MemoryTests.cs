using RadioLibrary.Dsp;
using RadioLibrary.Radio;

namespace RadioLibrary.Radio.Tests;

public class MemoryTests
{
    private static readonly Memory[] Some =
    [
        new() { Name = "Dom, \"north\"", Frequency = 145_600_000, Shift = -600_000, ToneSquelch = SubTone.Ctcss(77), TransmitTone = SubTone.Ctcss(77), Comment = "é" },
        new() { Name = "Tower", Frequency = 118_100_000, Mode = DemodMode.Am, Skip = true },
        new() { Name = "Code", Frequency = 446_006_250, FilterLow = -5000, FilterHigh = 5000, ToneSquelch = SubTone.Dcs(23), TransmitTone = SubTone.Dcs(23) },
        new() { Name = "Opens", Frequency = 430_125_000, Shift = 1_600_000, TransmitTone = SubTone.Ctcss(88.5) },
        new() { Name = "Both", Frequency = 430_150_000, TransmitTone = SubTone.Ctcss(100), ToneSquelch = SubTone.Dcs(754) },
        new() { Name = "Net", Frequency = 14_100_500, Mode = DemodMode.Usb },
    ];

    [Theory]
    [InlineData(".json")]
    [InlineData(".csv")]
    public void What_is_saved_comes_back(string kind)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + kind);
        try
        {
            MemoryFile.Save(path, Some);
            MemoryFile.Save(path, Some);
            Assert.Equal(Some, MemoryFile.Load(path));
            Assert.False(File.Exists(path + ".new"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Json_keeps_what_chirp_has_no_place_for()
    {
        Memory[] some = [Some[0] with { Group = "Repeaters", Mode = DemodMode.Digu, FilterLow = 100, FilterHigh = 3000.5, Frequency = 7_074_000.5 }];
        string text = MemoryFile.ToJson(some);
        Assert.Equal(some, MemoryFile.FromJson(text));
        Assert.Contains("\"77.0 Hz\"", text);
        Assert.Throws<FormatException>(() => MemoryFile.FromJson("{ \"a\": 1 }"));
        Assert.Throws<FormatException>(() => MemoryFile.FromJson("[{ \"Frequency\": 1, \"ToneSquelch\": \"loud\" }]"));
        Assert.Throws<FormatException>(() => MemoryFile.FromJson("[{ \"Name\": \"nowhere\" }]"));
    }

    [Fact]
    public void Files_of_chirp()
    {
        var read = MemoryFile.FromChirp("Location,Name,Frequency,Duplex,Offset,Tone,rToneFreq,cToneFreq,DtcsCode,DtcsPolarity,Mode,TStep,Skip,Comment\n"
            + "1,W1AW,146.520000,,0.600000,,88.5,88.5,023,NN,FM,5.00,,\r\n2,,0.000000,,,,,,,,,,,\n"
            + "3,SPLIT,145.500000,split,433.500000,DTCS,88.5,88.5,023,NR,NFM,5.00,S,\"two\nlines\"\n4,DIGI,439.5,-,7.6,TSQL,88.5,123.0,023,NN,DMR,12.5,P\n");
        Assert.Equal(["W1AW", "SPLIT", "DIGI"], read.Select(m => m.Name));
        Assert.Equal(new() { Name = "W1AW", Frequency = 146_520_000 }, read[0]);
        Assert.Equal((288e6, true, "two\nlines", -5000), (read[1].Shift, read[1].Skip, read[1].Comment, read[1].FilterLow));
        // Upside down it is another one.
        Assert.Equal((23, 47), (read[1].TransmitTone!.Code, read[1].ToneSquelch!.Code));
        Assert.Equal((DemodMode.Nfm, -7_600_000, 123.0), (read[2].Mode, read[2].Shift, read[2].ToneSquelch!.Hertz));
        Assert.Throws<FormatException>(() => MemoryFile.FromChirp("a,b\n1,2"));
        Assert.Throws<FormatException>(() => MemoryFile.FromChirp(""));
    }

    [Fact]
    public void Settings_for_the_receiver()
    {
        var settings = Some[2].ToSettings(446e6);
        Assert.Equal((6250, -5000, 5000, "D023"), (settings.Offset, settings.FilterLow, settings.FilterHigh, settings.ToneSquelch!.ToString()));
        Assert.Equal(200, Some[5].ToSettings(14.1e6).FilterLow);
    }

    // ── Scanner ──

    private sealed class Clock : TimeProvider
    {
        private long _now = 1000;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _now;
        public void Pass(int ms) => _now += ms;
    }

    /// <summary>Runs for some seconds in steps of 50 ms, and returns where it went.</summary>
    private static List<double> Run(Scanner scanner, Clock clock, double seconds, Func<double, bool> heard)
    {
        var tuned = new List<double>();
        void Note(Memory m) => tuned.Add(m.Frequency);
        scanner.Tune += Note;
        scanner.Start();
        for (int n = 0; n < seconds * 20; n++)
        {
            clock.Pass(50);
            scanner.Update(scanner.Current is { } at && heard(at.Frequency));
        }
        scanner.Tune -= Note;
        return tuned;
    }

    [Fact]
    public void Scans_round_and_leaves_some_out()
    {
        var clock = new Clock();
        var scanner = new Scanner(clock) { Places = [.. Scanner.Range(100, 104, 1), new() { Frequency = 200, Skip = true }] };
        Assert.Equal(5, scanner.Places.Count - 1);
        Assert.Equal([100, 101, 102, 103, 104, 100, 101], Run(scanner, clock, 1, _ => false));
        scanner.LockOut();
        Assert.Equal(101, Assert.Single(scanner.LockedOut));
        Assert.Equal(102, scanner.Current!.Frequency);
        Assert.DoesNotContain(101, Run(scanner, clock, 2, _ => false));
        scanner.ClearLockouts();
        Assert.Contains(101, Run(scanner, clock, 2, _ => false));
        Assert.Throws<ArgumentOutOfRangeException>(() => Scanner.Range(0, 1e9, 1));
    }

    [Fact]
    public void Stays_where_something_is_heard()
    {
        var clock = new Clock();
        var scanner = new Scanner(clock) { Places = Scanner.Range(1, 3, 1) };
        var found = new List<double>();
        scanner.Found += m => found.Add(m.Frequency);
        bool on = true;
        Assert.Equal([1, 2], Run(scanner, clock, 10, f => f == 2 && on));
        Assert.True(scanner.IsStopped);
        // A short pause is no end.
        on = false;
        Assert.Empty(Run(scanner, clock, 1.5, f => f == 2 && on));
        on = true;
        Assert.Empty(Run(scanner, clock, 1, f => f == 2 && on));
        on = false;
        Assert.Equal(3, Run(scanner, clock, 2.1, f => f == 2 && on)[0]);

        on = true;
        scanner.Resume = ScanResume.AfterTime;
        Assert.InRange(Run(scanner, clock, 12, f => f == 2 && on).Count, 4, 8);
        scanner.Resume = ScanResume.Never;
        Run(scanner, clock, 6, f => f == 2 && on);
        on = false;
        Assert.Empty(Run(scanner, clock, 60, f => f == 2 && on));
        scanner.Next();
        Assert.Equal(3, scanner.Current!.Frequency);
        scanner.Stop();
        Assert.False(scanner.IsStopped);
        Assert.All(found, f => Assert.Equal(2, f));
    }

    [Fact]
    public void Waits_longer_for_a_tone_and_has_patience_with_empty_lists()
    {
        var clock = new Clock();
        var scanner = new Scanner(clock) { Places = [new() { Frequency = 1, ToneSquelch = SubTone.Ctcss(100) }, new() { Frequency = 2 }] };
        Assert.Equal([1, 2, 1], Run(scanner, clock, 1, _ => false));
        scanner.Places = [];
        Assert.Empty(Run(scanner, clock, 1, _ => true));
        Assert.Null(scanner.Current);
        scanner.Places = [new() { Frequency = 5 }];
        Assert.Equal(5, scanner.Current!.Frequency);
    }

    // ── Band plan ──

    [Fact]
    public void Band_plans_make_sense()
    {
        foreach (var region in Enum.GetValues<ItuRegion>())
        {
            var plan = BandPlan.For(region);
            Assert.All(plan.Bands, b => Assert.True(b.Stop > b.Start && b.Name != "", b.ToString()));
            Assert.Equal(plan.Spots.Count, plan.Spots.Distinct().Count());
            // What belongs to radio amateurs lies in one of their bands.
            foreach (var spot in plan.Spots.Where(s => s.Name is "FT8" or "FT4" or "WSPR" or "PSK31" or "Beacons" or "SSB" or "FM call" || s.Name.StartsWith("APRS", StringComparison.Ordinal)))
                Assert.True(plan.At(spot.Frequency).Any(b => b.Use == BandUse.Amateur), $"{region}: {spot}");
            Assert.Equal("20 m", plan.At(14.2e6).First().Name);
            Assert.Equal(DemodMode.Wfm, plan.ModeAt(98e6));
            Assert.Equal(DemodMode.Lsb, plan.ModeAt(7.1e6));
            Assert.Equal(DemodMode.Digu, plan.ModeAt(14.074e6));
            Assert.Equal(DemodMode.Am, plan.ModeAt(121.5e6));
        }
        Assert.Contains(BandPlan.For(ItuRegion.Region2).At(146.52e6), b => b.Name == "2 m");
        Assert.DoesNotContain(BandPlan.For(ItuRegion.Region1).At(146.52e6), b => b.Name == "2 m");
        // The narrowest first
        Assert.Equal("Remote controls (ISM)", BandPlan.For(ItuRegion.Region1).At(433.92e6).First().Name);
        Assert.Equal(["2 m"], BandPlan.For(ItuRegion.Region1).Between(144.9e6, 145.1e6).Bands.Select(b => b.Name));
    }

    [Fact]
    public void A_band_plan_of_ones_own()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var plan = BandPlan.For(ItuRegion.Region1);
            plan.Save(path);
            var back = BandPlan.Load(path);
            Assert.Equal(plan.Bands, back.Bands);
            Assert.Equal(plan.Spots, back.Spots);
            File.WriteAllText(path, "{ \"bands\": [ { \"start\": 1e6, \"stop\": 2e6, \"name\": \"mine\", \"use\": \"Air\" } ] }");
            Assert.Equal(new Band(1e6, 2e6, "mine", BandUse.Air), Assert.Single(BandPlan.Load(path).Bands));
            File.WriteAllText(path, "[]");
            Assert.Throws<FormatException>(() => BandPlan.Load(path));
        }
        finally { File.Delete(path); }
    }
}
