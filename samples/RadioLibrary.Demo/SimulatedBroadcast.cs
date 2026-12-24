namespace RadioLibrary.Demo;

/// <summary>IQ samples of a broadcast FM station with stereo sound and RDS.</summary>
/// <param name="clock">How fast its clock runs. 1.0001 is 100 parts in a million too fast.</param>
public sealed class SimulatedBroadcast(int rate, double clock = 1)
{
    private const int PerBit = 256;
    private static readonly float[] Pulse = MakePulse();

    private readonly Random _random = new(5);
    private readonly List<bool> _bits = [];
    private long _sample;
    private double _phase, _bitTime;
    private int _group;

    /// <summary>Left and right at a time in seconds, -1 to 1.</summary>
    public Func<double, (double Left, double Right)> Sound { get; set; } = Chords;
    public bool Stereo { get; set; } = true;
    /// <summary>The part of the swing that RDS gets.</summary>
    public double RdsLevel { get; set; } = 0.04;
    /// <summary>In Hz.</summary>
    public double Offset { get; set; }
    public double Amplitude { get; set; } = 0.1;
    public double Noise { get; set; } = 0.0004;

    public int ProgramId { get; set; } = 0xD3A1;
    public string StationName { get; set; } = "RADIOLIB";
    public string RadioText { get; set; } = "A simulated station, in stereo and with RDS";

    private static (double, double) Chords(double t)
    {
        double left = 0, right = 0;
        for (int k = 0; k < 4; k++)
        {
            double tone = Math.Sin(2 * Math.PI * 262 * Math.Pow(1.5, k) * t) * Math.Max(0, Math.Sin(2 * Math.PI * (0.3 + 0.1 * k) * t + k)) * 0.4;
            double place = k / 3.0;
            left += tone * (1 - place);
            right += tone * place;
        }
        return (left, right);
    }

    /// <summary>One bit: the pulse of IEC 62106 up, and half a bit later down.</summary>
    private static float[] MakePulse()
    {
        static double Shape(double t) => Math.Abs(Math.Abs(8 * t) - 1) < 1e-6 ? 1 : 4 / Math.PI * Math.Cos(4 * Math.PI * t) / (1 - 64 * t * t);
        return [.. Enumerable.Range(0, 6 * PerBit).Select(n => (double)n / PerBit - 3).Select(t => (float)((Shape(t + 0.25) - Shape(t - 0.25)) / 1.4))];
    }

    public float[] Next(double seconds)
    {
        var iq = new float[(int)Math.Round(rate * seconds) * 2];
        for (int n = 0; n < iq.Length; n += 2, _sample++)
        {
            double t = _sample * clock / rate, pilot = 2 * Math.PI * 19000 * t;
            var (left, right) = Sound(t);
            double swing = 0.85 * (left + right) / 2;
            if (Stereo) swing += 0.85 * (left - right) / 2 * Math.Sin(2 * pilot) + 0.09 * Math.Sin(pilot);
            if (RdsLevel > 0) swing += RdsLevel * NextRds(1187.5 * clock / rate) * Math.Sin(3 * pilot);
            _phase = (_phase + (Offset + 75000 * swing) / rate) % 1;
            iq[n] = (float)(Amplitude * Math.Cos(2 * Math.PI * _phase) + Noise * Gauss());
            iq[n + 1] = (float)(Amplitude * Math.Sin(2 * Math.PI * _phase) + Noise * Gauss());
        }
        return iq;
    }

    private double Gauss() => Noise == 0 ? 0 : Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());

    private double NextRds(double step)
    {
        // Six bits reach into every moment.
        while (_bits.Count < 7) AddGroup();
        double value = 0;
        for (int k = 0; k < 6; k++) value += (_bits[k] ? 1 : -1) * Pulse[Math.Min(Pulse.Length - 1, (int)((_bitTime + 5 - k) * PerBit))];
        _bitTime += step;
        if (_bitTime >= 1)
        {
            _bitTime -= 1;
            _bits.RemoveAt(0);
        }
        return value;
    }

    private bool _last;

    private void AddGroup()
    {
        string name = StationName.PadRight(8), text = (RadioText + "\r").PadRight((RadioText.Length + 4) / 4 * 4);
        int turn = _group++, parts = text.Length / 4, b = 0x0400 | 10 << 5, c, d;
        if (turn % 40 == 39)
        {
            // Noon UTC on 1 January 2026, two hours ahead
            int day = (new DateTime(2026, 1, 1) - new DateTime(1858, 11, 17)).Days;
            (b, c, d) = (b | 4 << 12 | day >> 15, (day & 0x7FFF) << 1 | 12 >> 4, (12 & 15) << 12 | 0 << 6 | 4);
        }
        else if (turn % 2 == 0)
        {
            int part = turn / 2 % 4;
            // Music; also on 89.1 and 101.3 MHz
            (b, c, d) = (b | 8 | part, 16 << 8 | 138, name[2 * part] << 8 | name[2 * part + 1]);
        }
        else
        {
            int part = turn / 2 % parts;
            (b, c, d) = (b | 2 << 12 | part, text[4 * part] << 8 | text[4 * part + 1], text[4 * part + 2] << 8 | text[4 * part + 3]);
        }
        AddBlock(ProgramId, 0x0FC);
        AddBlock(b, 0x198);
        AddBlock(c, 0x168);
        AddBlock(d, 0x1B4);
    }

    /// <summary>16 bits and their check: x^10 + x^8 + x^7 + x^5 + x^4 + x^3 + 1, plus the offset that names the block.</summary>
    public static int Block(int info, int offset)
    {
        int check = 0;
        for (int n = 15; n >= 0; n--)
        {
            bool carry = (check >> 9 & 1) != (info >> n & 1);
            check = check << 1 & 0x3FF;
            if (carry) check ^= 0b0110111001;
        }
        return info << 10 | check ^ offset;
    }

    private void AddBlock(int info, int offset)
    {
        int block = Block(info, offset);
        // A one is sent as a change.
        for (int n = 25; n >= 0; n--) _bits.Add(_last ^= (block >> n & 1) != 0);
    }
}
