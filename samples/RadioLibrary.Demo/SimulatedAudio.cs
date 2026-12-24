namespace RadioLibrary.Demo;

/// <summary>Stereo sound: chords on the left, a voice-like buzz on the right, a steady 700 Hz tone and some noise on both.</summary>
public sealed class SimulatedAudio
{
    public const int Rate = 48000;

    private readonly Random _random = new(2);
    private long _sample;
    private double _pink;

    public float[] Next(double seconds)
    {
        var sound = new float[(int)(Rate * seconds) * 2];
        for (int i = 0; i < sound.Length; i += 2, _sample++)
        {
            double t = (double)_sample / Rate, beat = t * 2 % 1, chord = 0, voice = 0;
            double root = 110 * Math.Pow(2, new[] { 0, 5, 7, 3 }[(int)(t / 2) % 4] / 12.0);
            foreach (double note in new[] { 0.5, 1, 1.26, 1.5, 2, 4, 8 }) chord += Math.Sin(2 * Math.PI * root * note * t) / Math.Sqrt(note);
            double pitch = 140 + 20 * Math.Sin(2 * Math.PI * 0.7 * t), phase = 2 * Math.PI * pitch * t;
            for (int h = 1; h <= 18; h++) voice += Math.Sin(phase * h) * Math.Exp(-Math.Pow((h * 140 - 600 - 300 * Math.Sin(t * 5)) / 700, 2));
            _pink = _pink * 0.97 + (_random.NextDouble() - 0.5) * 0.03;
            double both = 0.03 * Math.Sin(2 * Math.PI * 700 * t) + _pink * 0.5 + (_random.NextDouble() - 0.5) * 0.002;
            sound[i] = (float)(chord * 0.12 * Math.Exp(-beat * 2) + both);
            sound[i + 1] = (float)(voice * 0.08 * (0.5 + 0.5 * Math.Sin(t * 9)) + both);
        }
        return sound;
    }
}
