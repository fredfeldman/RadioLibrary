using System.Text.Json;
using System.Text.Json.Serialization;
using RadioLibrary.Dsp;

namespace RadioLibrary.Radio;

/// <summary>The three parts of the world by which frequencies are given out.</summary>
public enum ItuRegion
{
    /// <summary>Europe, Africa, the Middle East and the north of Asia.</summary>
    Region1 = 1,
    /// <summary>The Americas.</summary>
    Region2,
    /// <summary>The south and east of Asia, Australia and Oceania.</summary>
    Region3,
}

/// <summary>Who uses a band.</summary>
public enum BandUse
{
    Other, Amateur, Broadcast, Air, Marine, Satellite, Personal, Data,
}

/// <summary>A range of frequencies, and what is there.</summary>
/// <param name="Start">In Hz.</param>
/// <param name="Stop">In Hz.</param>
/// <param name="Mode">The usual one, if there is one.</param>
public sealed record Band(double Start, double Stop, string Name, BandUse Use = BandUse.Other, DemodMode? Mode = null)
{
    public bool Contains(double frequency) => frequency >= Start && frequency <= Stop;
}

/// <summary>A frequency where something is known to be.</summary>
/// <param name="Frequency">In Hz, as the radio shows it: without a carrier, the one of the carrier that is left out.</param>
public sealed record Spot(double Frequency, string Name, DemodMode Mode);

/// <summary>What is where.</summary>
/// <remarks>
/// The built in one tells what is usual in a region. It is there to find one's way, and not to know where one may transmit: that
/// differs from country to country. Make one for your own with <see cref="Load"/>.
/// </remarks>
public sealed record BandPlan(IReadOnlyList<Band> Bands, IReadOnlyList<Spot> Spots)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The bands with this frequency, the narrowest first.</summary>
    public IEnumerable<Band> At(double frequency) => Bands.Where(b => b.Contains(frequency)).OrderBy(b => b.Stop - b.Start);

    /// <summary>The bands and spots between two frequencies.</summary>
    public BandPlan Between(double start, double stop) =>
        new([.. Bands.Where(b => b.Stop > start && b.Start < stop)], [.. Spots.Where(s => s.Frequency >= start && s.Frequency <= stop)]);

    /// <summary>The usual mode at a frequency: of a spot, of the band, or what radio amateurs and others mostly use there.</summary>
    public DemodMode ModeAt(double frequency)
    {
        if (Spots.Where(s => Math.Abs(s.Frequency - frequency) < 50).MinBy(s => Math.Abs(s.Frequency - frequency)) is { } spot) return spot.Mode;
        foreach (var band in At(frequency)) if (band.Mode is { } mode) return mode;
        return frequency > 30e6 ? DemodMode.Nfm : frequency >= 10e6 ? DemodMode.Usb : DemodMode.Lsb;
    }

    /// <exception cref="FormatException">The file is of another kind.</exception>
    public static BandPlan Load(string path)
    {
        try
        {
            var plan = JsonSerializer.Deserialize<BandPlan>(File.ReadAllText(path), Options);
            return new([.. (plan?.Bands ?? []).Where(b => b is not null && b.Stop > b.Start)], [.. (plan?.Spots ?? []).Where(s => s is not null)]);
        }
        catch (JsonException e) { throw new FormatException("This is no band plan: " + e.Message, e); }
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options));

    /// <summary>The built in one.</summary>
    public static BandPlan For(ItuRegion region) => region switch
    {
        ItuRegion.Region1 => _one ??= Make(1), ItuRegion.Region2 => _two ??= Make(2), ItuRegion.Region3 => _three ??= Make(3), _ => throw new ArgumentOutOfRangeException(nameof(region)),
    };

    private static BandPlan? _one, _two, _three;

    private static BandPlan Make(int region)
    {
        var bands = new List<Band>();
        var spots = new List<Spot>();
        // In kHz
        void Add(BandUse use, DemodMode? mode, params (double Start, double Stop, string Name)[] some) => bands.AddRange(some.Select(b => new Band(b.Start * 1000, b.Stop * 1000, b.Name, use, mode)));
        void Mark(DemodMode mode, string name, params double[] some) => spots.AddRange(some.Select(s => new Spot(Math.Round(s * 1000), name, mode)));
        T By<T>(T one, T two, T three) => region switch { 1 => one, 2 => two, _ => three };

        // ── Radio amateurs ──
        Add(BandUse.Amateur, DemodMode.Cw, (135.7, 137.8, "2200 m"), (472, 479, "630 m"), (10_100, 10_150, "30 m"));
        Add(BandUse.Amateur, DemodMode.Lsb, (By(1810, 1800, 1800), 2000, "160 m"), (3500, By(3800, 4000, 3900), "80 m"), (7000, By(7200, 7300, 7200), "40 m"));
        Add(BandUse.Amateur, DemodMode.Usb, (5351.5, 5366.5, "60 m"), (14_000, 14_350, "20 m"), (18_068, 18_168, "17 m"), (21_000, 21_450, "15 m"), (24_890, 24_990, "12 m"),
            (28_000, 29_700, "10 m"), (50_000, By(52_000, 54_000, 54_000), "6 m"));
        Add(BandUse.Amateur, DemodMode.Nfm, (144_000, By(146_000, 148_000, 148_000), "2 m"), (By(430_000, 420_000, 430_000), By(440_000, 450_000, 440_000), "70 cm"), (1_240_000, 1_300_000, "23 cm"),
            (2_300_000, 2_450_000, "13 cm"), (5_650_000, By(5_850_000, 5_925_000, 5_850_000), "6 cm"), (10_000_000, 10_500_000, "3 cm"));
        if (region == 1) Add(BandUse.Amateur, DemodMode.Nfm, (70_000, 70_500, "4 m"));
        else Add(BandUse.Amateur, DemodMode.Nfm, (3_300_000, 3_500_000, "9 cm"));
        if (region == 2) Add(BandUse.Amateur, DemodMode.Nfm, (220_000, 225_000, "1.25 m"), (902_000, 928_000, "33 cm"));

        Mark(DemodMode.Digu, "FT8", 1840, 3573, 5357, 7074, 10_136, 14_074, 18_100, 21_074, 24_915, 28_074, 50_313, 144_174, 432_174);
        Mark(DemodMode.Digu, "FT4", 3575, 7047.5, 10_140, 14_080, 18_104, 21_140, 24_919, 28_180, 50_318);
        Mark(DemodMode.Digu, "WSPR", 1836.6, 3568.6, 7038.6, 10_138.7, 14_095.6, 18_104.6, 21_094.6, 24_924.6, 28_124.6, 50_293, 144_489);
        Mark(DemodMode.Digu, "PSK31", 3580, By(7040, 7070, 7040), 14_070, 21_070, 28_120);
        Mark(DemodMode.Cw, "Beacons", 14_100, 18_110, 21_150, 24_930, 28_200);
        Mark(DemodMode.Cw, "CW, low power", 3560, 7030, 14_060, 21_060, 28_060);
        Mark(DemodMode.Usb, "Pictures (SSTV)", 14_230);
        Mark(DemodMode.Usb, "SSB", 50_150, By(144_300, 144_200, 144_100), By(432_200, 432_100, 432_100));
        Mark(DemodMode.Nfm, "FM call", By([145_500, 433_500], [146_520, 446_000], new double[] { 145_000, 433_000 }));
        if (region == 3) { Mark(DemodMode.Nfm, "APRS (Japan, China)", 144_640); Mark(DemodMode.Nfm, "APRS (Australia)", 145_175); }
        else Mark(DemodMode.Nfm, "APRS", By(144_800, 144_390, 0));
        Mark(DemodMode.Nfm, "Space station, packet", 145_825);
        Mark(DemodMode.Nfm, "Space station, voice", 145_800);

        // ── Broadcast ──
        if (region == 1) Add(BandUse.Broadcast, DemodMode.Am, (148.5, 283.5, "Long wave"));
        Add(BandUse.Broadcast, DemodMode.Am, (By(526.5, 525, 526.5), By(1606.5, 1705, 1606.5), "Medium wave"), (2300, 2495, "120 m broadcast"), (3200, 3400, "90 m broadcast"),
            (4750, 4995, "60 m broadcast"), (5900, 6200, "49 m broadcast"), (By(7200, 7300, 7200), 7450, "41 m broadcast"), (9400, 9900, "31 m broadcast"), (11_600, 12_100, "25 m broadcast"),
            (13_570, 13_870, "22 m broadcast"), (15_100, 15_800, "19 m broadcast"), (17_480, 17_900, "16 m broadcast"), (18_900, 19_020, "15 m broadcast"),
            (21_450, 21_850, "13 m broadcast"), (25_670, 26_100, "11 m broadcast"));
        if (region != 2) Add(BandUse.Broadcast, DemodMode.Am, (region == 1 ? 3950 : 3900, 4000, "75 m broadcast"));
        Add(BandUse.Broadcast, DemodMode.Wfm, (87_500, 108_000, "FM broadcast"));
        if (region != 2) Add(BandUse.Broadcast, null, (174_000, 230_000, "TV and DAB"));
        else Add(BandUse.Broadcast, null, (174_000, 216_000, "TV"));
        Mark(DemodMode.Am, "Time signal", By([5000, 10_000, 15_000], [2500, 5000, 10_000, 15_000, 20_000], new double[] { 5000, 10_000, 15_000 }));

        // ── Others ──
        Add(BandUse.Air, null, (108_000, 117_975, "Air navigation"));
        Add(BandUse.Air, DemodMode.Am, (117_975, 137_000, "Air"), (225_000, 400_000, "Military air"));
        Add(BandUse.Satellite, null, (137_000, 138_000, "Weather satellites"), (400_150, 401_000, "Satellites"), (1_525_000, 1_559_000, "Satellites (L band)"), (1_559_000, 1_610_000, "Satellite navigation"));
        Add(BandUse.Data, null, (400_000, 406_000, "Weather balloons"), (2_400_000, 2_483_500, "Wi-Fi and Bluetooth"), (1_089_000, 1_091_000, "Aircraft positions (ADS-B)"));
        Add(BandUse.Marine, DemodMode.Nfm, (156_000, 162_050, "Marine and services"));
        Add(BandUse.Personal, DemodMode.Am, (26_965, 27_405, "CB"));
        Mark(DemodMode.Am, "Air emergency", 121_500);
        Mark(DemodMode.Nfm, "Marine channel 16", 156_800);
        Mark(DemodMode.Nfm, "Ship positions (AIS)", 161_975, 162_025);
        if (region == 1)
        {
            Add(BandUse.Personal, DemodMode.Nfm, (446_000, 446_200, "PMR446"));
            Add(BandUse.Data, null, (433_050, 434_790, "Remote controls (ISM)"), (863_000, 870_000, "Small devices"));
        }
        if (region == 2)
        {
            Add(BandUse.Personal, DemodMode.Nfm, (462_550, 462_725, "FRS and GMRS"), (467_550, 467_725, "FRS and GMRS"));
            Mark(DemodMode.Nfm, "Weather radio", 162_400, 162_425, 162_450, 162_475, 162_500, 162_525, 162_550);
        }
        return new([.. bands.OrderBy(b => b.Start)], [.. spots.OrderBy(s => s.Frequency)]);
    }
}
