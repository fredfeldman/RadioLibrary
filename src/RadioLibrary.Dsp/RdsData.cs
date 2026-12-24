namespace RadioLibrary.Dsp;

/// <summary>What a broadcast FM station tells about itself by RDS. It does not change; a new one comes when there is news.</summary>
public sealed record RdsData
{
    /// <summary>Nothing received.</summary>
    public static RdsData None { get; } = new();

    private static readonly string[] Names =
    [
        "", "News", "Current affairs", "Information", "Sport", "Education", "Drama", "Culture", "Science", "Varied", "Pop music", "Rock music",
        "Easy listening", "Light classical", "Serious classical", "Other music", "Weather", "Finance", "Children's programmes", "Social affairs",
        "Religion", "Phone-in", "Travel", "Leisure", "Jazz music", "Country music", "National music", "Oldies music", "Folk music", "Documentary",
        "Alarm test", "Alarm",
    ];

    private static readonly string[] AmericanNames =
    [
        "", "News", "Information", "Sports", "Talk", "Rock", "Classic rock", "Adult hits", "Soft rock", "Top 40", "Country", "Oldies", "Soft",
        "Nostalgia", "Jazz", "Classical", "Rhythm and blues", "Soft rhythm and blues", "Language", "Religious music", "Religious talk",
        "Personality", "Public", "College", "Spanish talk", "Spanish music", "Hip hop", "", "", "Weather", "Emergency test", "Emergency",
    ];

    /// <summary>The number of the station, called PI. Null until it is known.</summary>
    public int? ProgramId { get; init; }

    /// <summary>Up to 8 letters, called PS.</summary>
    public string StationName { get; init; } = "";

    /// <summary>Up to 64 letters: often the title that plays.</summary>
    public string RadioText { get; init; } = "";

    /// <summary>From 0, unknown, to 31. See <see cref="ProgramTypeName"/>.</summary>
    public int ProgramType { get; init; }

    /// <summary>The station has traffic announcements.</summary>
    public bool TrafficProgram { get; init; }

    /// <summary>There is one now.</summary>
    public bool TrafficAnnouncement { get; init; }

    public bool IsMusic { get; init; }

    /// <summary>As sent, once a minute, with the offset of the station's place.</summary>
    public DateTimeOffset? Clock { get; init; }

    /// <summary>In Hz, where the same programme can be heard too.</summary>
    public IReadOnlyList<double> AlternativeFrequencies { get; init; } = [];

    /// <summary>The kind of programme, in English.</summary>
    /// <param name="american">The numbers mean other things in North America.</param>
    public string ProgramTypeName(bool american = false) => (american ? AmericanNames : Names)[ProgramType & 31];
}
