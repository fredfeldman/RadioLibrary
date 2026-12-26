namespace RadioLibrary;

/// <summary>Carries sound from a view model to the audio displays, oscilloscopes and the like bound to it. It does not keep them alive.</summary>
public sealed class AudioFeed
{
    internal DisplayList<AudioDisplay> Displays { get; } = new();
    internal DisplayList<SampleDisplay> Samples { get; } = new();

    /// <summary>Sends sound. Call it from any thread, with blocks of any size.</summary>
    /// <param name="samples">-1 to 1, the channels taking turns. Copied before this returns.</param>
    /// <param name="sampleRate">0 leaves that of the control.</param>
    /// <param name="channels">0 leaves that of the control.</param>
    public void Push(ReadOnlySpan<float> samples, int sampleRate = 0, int channels = 0)
    {
        foreach (var display in Displays.Current()) display.Push(samples, sampleRate, channels);
        foreach (var display in Samples.Current()) display.Push(samples, sampleRate, channels);
    }

    /// <summary>Sends 16-bit sound. Call it from any thread, with blocks of any size.</summary>
    /// <inheritdoc cref="Push(ReadOnlySpan{float}, int, int)"/>
    public void Push(ReadOnlySpan<short> samples, int sampleRate = 0, int channels = 0)
    {
        foreach (var display in Displays.Current()) display.Push(samples, sampleRate, channels);
        var others = Samples.Current();
        if (others.Count == 0) return;
        var copy = new float[samples.Length];
        for (int n = 0; n < copy.Length; n++) copy[n] = samples[n] / 32768f;
        foreach (var display in others) display.Push(copy, sampleRate, channels);
    }
}
