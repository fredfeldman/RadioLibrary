namespace RadioLibrary;

/// <summary>Carries sound from a view model to the audio displays bound to it. It does not keep them alive.</summary>
public sealed class AudioFeed
{
    internal DisplayList<AudioDisplay> Displays { get; } = new();

    /// <summary>Sends sound. Call it from any thread, with blocks of any size.</summary>
    /// <param name="samples">-1 to 1, the channels taking turns. Copied before this returns.</param>
    /// <param name="sampleRate">0 leaves that of the control.</param>
    /// <param name="channels">0 leaves that of the control.</param>
    public void Push(ReadOnlySpan<float> samples, int sampleRate = 0, int channels = 0)
    {
        foreach (var display in Displays.Current()) display.Push(samples, sampleRate, channels);
    }

    /// <summary>Sends 16-bit sound. Call it from any thread, with blocks of any size.</summary>
    /// <inheritdoc cref="Push(ReadOnlySpan{float}, int, int)"/>
    public void Push(ReadOnlySpan<short> samples, int sampleRate = 0, int channels = 0)
    {
        foreach (var display in Displays.Current()) display.Push(samples, sampleRate, channels);
    }
}
