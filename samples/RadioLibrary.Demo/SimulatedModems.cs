using RadioLibrary.Dsp;

namespace RadioLibrary.Demo;

/// <summary>The sound of stations that send text, to try the decoders with.</summary>
public static class SimulatedModems
{
    public static float[] Morse(string text, int rate, double wordsPerMinute = 20, double pitch = 700, double loud = 0.3)
    {
        double dot = 1.2 / wordsPerMinute;
        var parts = new List<(bool On, double Dots)>();
        foreach (char c in text)
        {
            if (c == ' ') { parts.Add((false, 4)); continue; }
            foreach (char s in CwDecoder.Morse(c) ?? "") parts.AddRange([(true, s == '.' ? 1 : 3), (false, 1)]);
            parts.Add((false, 2));
        }
        var sound = new List<float>();
        double end = 0, level = 0;
        foreach (var (on, dots) in parts)
            for (end += dots * dot * rate; sound.Count < end;)
            {
                // Soft edges of 5 ms, or it would click.
                level = Math.Clamp(level + (on ? 1 : -1) / (0.005 * rate), 0, 1);
                sound.Add((float)(loud * level * Math.Sin(2 * Math.PI * pitch * sound.Count / rate)));
            }
        return [.. sound];
    }

    public static float[] Rtty(string text, int rate, double center = 2210, double shift = 170, double baud = 45.45, double loud = 0.3)
    {
        var bits = new List<(bool Mark, double Length)> { (true, 12) };
        foreach (int code in RttyDecoder.Encode(text))
        {
            bits.Add((false, 1));
            for (int n = 0; n < 5; n++) bits.Add(((code >> n & 1) != 0, 1));
            bits.Add((true, 1.5));
        }
        bits.Add((true, 12));
        return Tones(bits.Select(b => (center + (b.Mark ? -shift : shift) / 2, b.Length / baud)), rate, loud);
    }

    public static float[] Psk31(string text, int rate, double frequency = 1000, double loud = 0.3)
    {
        // Turning over and over at first, so that the other can find the clock.
        string bits = new string('0', 40) + string.Concat(text.Select(c => Psk31Decoder.Varicode(c) + "00")) + new string('1', 32);
        double symbol = rate / 31.25;
        var sound = new float[(int)((bits.Length + 1) * symbol)];
        int now = 1;
        for (int n = 0, at = 0; n < bits.Length; n++)
        {
            int next = bits[n] == '0' ? -now : now;
            for (; at < (n + 1) * symbol; at++)
            {
                double t = at / symbol - n, turn = 0.5 - 0.5 * Math.Cos(Math.PI * t);
                sound[at] = (float)(loud * (now + (next - now) * turn) * Math.Cos(2 * Math.PI * frequency * at / rate));
            }
            now = next;
        }
        return sound;
    }

    public static float[] Packet(Ax25Frame frame, int rate, double baud = 1200, double mark = 1200, double space = 2200, double loud = 0.3, int flags = 40)
    {
        var bits = new List<bool>();
        void Flag() => bits.AddRange([false, true, true, true, true, true, true, false]);
        for (int n = 0; n < flags; n++) Flag();
        int ones = 0;
        foreach (byte b in frame.ToBytes())
            for (int n = 0; n < 8; n++)
            {
                bool one = (b >> n & 1) != 0;
                bits.Add(one);
                ones = one ? ones + 1 : 0;
                if (ones != 5) continue;
                bits.Add(false);
                ones = 0;
            }
        for (int n = 0; n < 3; n++) Flag();
        bool high = true;
        return Tones(bits.Select(one => ((high = one ? high : !high) ? mark : space, 1 / baud)), rate, loud);
    }

    private static float[] Tones(IEnumerable<(double Hz, double Seconds)> tones, int rate, double loud)
    {
        var sound = new List<float>();
        double phase = 0, end = 0;
        foreach (var (hz, seconds) in tones)
            for (end += seconds * rate; sound.Count < end; phase += 2 * Math.PI * hz / rate) sound.Add((float)(loud * Math.Sin(phase)));
        return [.. sound];
    }
}
