using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RadioLibrary.Dsp;

namespace RadioLibrary.Radio;

/// <summary>A station to come back to.</summary>
public sealed record Memory
{
    public string Name { get; init; } = "";

    /// <summary>In Hz.</summary>
    public required double Frequency { get; init; }

    // Always written: AM is the first of the modes, and would be taken for none.
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public DemodMode Mode { get; init; } = DemodMode.Nfm;

    /// <summary>To sort them by: "Repeaters", "Air".</summary>
    public string Group { get; init; } = "";

    /// <summary>In Hz, as <see cref="ReceiverSettings.FilterLow"/>. Null is the usual one of the mode.</summary>
    public double? FilterLow { get; init; }
    /// <summary>In Hz, as <see cref="ReceiverSettings.FilterHigh"/>.</summary>
    public double? FilterHigh { get; init; }

    /// <summary>There is silence without this tone or code.</summary>
    public SubTone? ToneSquelch { get; init; }

    /// <summary>What has to be sent to open the repeater.</summary>
    public SubTone? TransmitTone { get; init; }

    /// <summary>In Hz, how far above it is sent: -600000 for most repeaters on 2 m.</summary>
    public double Shift { get; init; }

    /// <summary>A <see cref="Scanner"/> leaves it out.</summary>
    public bool Skip { get; init; }

    public string Comment { get; init; } = "";

    /// <summary>What a <see cref="Receiver"/> needs. The offset is from the centre of its samples.</summary>
    /// <param name="center">In Hz, <see cref="IqSource.CenterFrequency"/>.</param>
    public ReceiverSettings ToSettings(double center)
    {
        var settings = ReceiverSettings.For(Mode);
        return settings with { Offset = Frequency - center, FilterLow = FilterLow ?? settings.FilterLow, FilterHigh = FilterHigh ?? settings.FilterHigh, ToneSquelch = ToneSquelch };
    }

    public override string ToString() => (Name == "" ? "" : Name + "  ") + (Frequency / 1e6).ToString("0.000###", CultureInfo.InvariantCulture) + " " + Mode.ToString().ToUpperInvariant();
}

/// <summary>Keeps memories in a file. JSON keeps all; CSV is the form of CHIRP, the program that fills two-way radios.</summary>
public static class MemoryFile
{
    private sealed class ToneText : JsonConverter<SubTone>
    {
        public override SubTone? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Tone(reader.GetString());
        public override void Write(Utf8JsonWriter writer, SubTone value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, PropertyNameCaseInsensitive = true, AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip, Converters = { new ToneText(), new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>What <see cref="SubTone.ToString"/> writes.</summary>
    private static SubTone? Tone(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        try
        {
            if (text[0] is 'D' or 'd') return SubTone.Dcs(int.Parse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture));
            return SubTone.Ctcss(double.Parse(text.Split(' ')[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException) { throw new FormatException($"\"{text}\" is no tone.", e); }
    }

    /// <exception cref="FormatException">The file is of another kind.</exception>
    public static IReadOnlyList<Memory> Load(string path)
    {
        string text = File.ReadAllText(path);
        return IsCsv(path) ? FromChirp(text) : FromJson(text);
    }

    public static void Save(string path, IEnumerable<Memory> memories)
    {
        string text = IsCsv(path) ? ToChirp(memories) : ToJson(memories);
        // First beside it, so that the old one is still there if this fails.
        string fresh = path + ".new";
        File.WriteAllText(fresh, text, new UTF8Encoding(false));
        File.Move(fresh, path, true);
    }

    private static bool IsCsv(string path) => Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);

    public static string ToJson(IEnumerable<Memory> memories) => JsonSerializer.Serialize(memories.ToArray(), Options);

    public static IReadOnlyList<Memory> FromJson(string text)
    {
        try { return JsonSerializer.Deserialize<Memory[]>(text, Options)?.Where(m => m is not null).ToArray() ?? []; }
        catch (JsonException e) { throw new FormatException("This is no list of memories: " + e.Message, e); }
    }

    // ── CHIRP ──

    private const string Columns = "Location,Name,Frequency,Duplex,Offset,Tone,rToneFreq,cToneFreq,DtcsCode,DtcsPolarity,RxDtcsCode,CrossMode,Mode,TStep,Skip,Power,Comment,URCALL,RPT1CALL,RPT2CALL,DVCODE";

    /// <summary>What a two-way radio cannot do, such as SSB, goes into the file, but the radio will refuse it. Groups are not kept.</summary>
    public static string ToChirp(IEnumerable<Memory> memories)
    {
        var text = new StringBuilder(Columns).Append("\r\n");
        int n = 0;
        foreach (var m in memories)
        {
            var (send, hear) = (m.TransmitTone, m.ToneSquelch);
            string tone = (send, hear) switch
            {
                (null, null) => "",
                ({ Hertz: > 0 }, null) => "Tone",
                _ when send == hear => hear!.Code > 0 ? "DTCS" : "TSQL",
                _ => "Cross",
            };
            string cross = tone == "Cross" ? Kind(send) + "->" + Kind(hear) : "Tone->Tone";
            string mode = m.Mode switch
            {
                DemodMode.Nfm => m.FilterHigh - m.FilterLow < 12000 ? "NFM" : "FM", DemodMode.Sam => "AM", DemodMode.Dsb or DemodMode.Digu or DemodMode.Raw => "USB", DemodMode.Digl => "LSB",
                _ => m.Mode.ToString().ToUpperInvariant(),
            };
            text.AppendJoin(',', n++, Quoted(m.Name), Mega(m.Frequency), m.Shift > 0 ? "+" : m.Shift < 0 ? "-" : "", Mega(Math.Abs(m.Shift)), tone,
                Hertz(send), Hertz(hear), Code(send ?? hear), "NN", Code(hear ?? send), cross, mode, "5.00", m.Skip ? "S" : "", "", Quoted(m.Comment), "", "", "", "").Append("\r\n");
        }
        return text.ToString();

        static string Kind(SubTone? tone) => tone is null ? "" : tone.Code > 0 ? "DTCS" : "Tone";
        static string Mega(double hz) => (hz / 1e6).ToString("0.000000", CultureInfo.InvariantCulture);
        static string Hertz(SubTone? tone) => (tone is { Hertz: > 0 and var hz } ? hz : 88.5).ToString("0.0", CultureInfo.InvariantCulture);
        static string Code(SubTone? tone) => (tone is { Code: > 0 and var code } ? code : 23).ToString("000", CultureInfo.InvariantCulture);
        static string Quoted(string s) => s.AsSpan().IndexOfAny(",\"\r\n") < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>Digital voice becomes NFM. It can be found then, but not understood.</summary>
    public static IReadOnlyList<Memory> FromChirp(string text)
    {
        var rows = Rows(text);
        var names = rows.Count == 0 ? [] : rows[0].Select(c => c.Trim().TrimStart('\uFEFF')).ToList();
        if (!names.Contains("Frequency")) throw new FormatException("This is no list of memories from CHIRP: there is no column named Frequency.");
        var memories = new List<Memory>();
        for (int n = 1; n < rows.Count; n++)
        {
            var row = rows[n];
            string Of(string name) => names.IndexOf(name) is >= 0 and var at && at < row.Length ? row[at].Trim() : "";
            // Empty places are in some files.
            if (Number(Of("Frequency")) is not (> 0 and var frequency)) continue;
            double shift = Number(Of("Offset")) ?? 0;
            string mode = Of("Mode").ToUpperInvariant();
            bool inverted(int at) => Of("DtcsPolarity") is { Length: 2 } p && p[at] == 'R';
            SubTone? Hz(string column) => Number(Of(column)) is >= 60 and <= 260 and var hz ? SubTone.Ctcss(hz) : null;
            SubTone? Dcs(string column, int at) => int.TryParse(Of(column), out int code) && SubTone.Codes.Contains(code) ? SubTone.Dcs(code, inverted(at)) : null;
            var cross = Of("CrossMode").Split("->");
            SubTone? Cross(int at) => cross.Length < 2 ? null : cross[at] switch
            {
                "Tone" => Hz(at == 0 ? "rToneFreq" : "cToneFreq"), "DTCS" => Dcs(at == 0 || Of("RxDtcsCode") == "" ? "DtcsCode" : "RxDtcsCode", at), _ => null,
            };
            var (send, hear) = Of("Tone") switch
            {
                "Tone" => (Hz("rToneFreq"), null), "TSQL" => (Hz("cToneFreq"), Hz("cToneFreq")), "DTCS" => (Dcs("DtcsCode", 0), Dcs("DtcsCode", 1)), "Cross" => (Cross(0), Cross(1)),
                _ => ((SubTone?)null, (SubTone?)null),
            };
            memories.Add(new()
            {
                Name = Of("Name"), Frequency = Math.Round(frequency * 1e6), Comment = Of("Comment"), Skip = Of("Skip") is "S" or "P", TransmitTone = send, ToneSquelch = hear,
                // With "split", the offset is the frequency to send on.
                Shift = Math.Round(1e6 * Of("Duplex") switch { "+" => shift, "-" => -shift, "split" when shift > 0 => shift - frequency, _ => 0 }),
                Mode = mode switch
                {
                    "WFM" => DemodMode.Wfm, "AM" or "NAM" => DemodMode.Am, "USB" => DemodMode.Usb, "LSB" => DemodMode.Lsb, "CW" or "CWR" => DemodMode.Cw,
                    "RTTY" or "PKT" or "DIG" when frequency < 30 => DemodMode.Digl, _ => DemodMode.Nfm,
                },
                FilterLow = mode == "NFM" ? -5000 : null, FilterHigh = mode == "NFM" ? 5000 : null,
            });
        }
        return memories;
    }

    private static double? Number(string text) => double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) ? value : null;

    private static List<string[]> Rows(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int n = 0; n <= text.Length; n++)
        {
            char c = n < text.Length ? text[n] : '\n';
            if (quoted && n < text.Length)
            {
                if (c != '"') cell.Append(c);
                else if (n + 1 < text.Length && text[n + 1] == '"') { cell.Append('"'); n++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c is ',' or '\n')
            {
                row.Add(cell.ToString());
                cell.Clear();
                if (c == ',') continue;
                if (row.Count > 1 || row[0] != "") rows.Add([.. row]);
                row.Clear();
            }
            else if (c != '\r') cell.Append(c);
        }
        return rows;
    }
}
