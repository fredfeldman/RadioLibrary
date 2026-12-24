namespace RadioLibrary;

/// <summary>
/// Carries spectra from a view model to the displays bound to it, so that one push reaches a spectrum and a
/// waterfall and the view model needs no reference to either. It does not keep the displays alive.
/// </summary>
public sealed class RfFeed
{
    internal DisplayList<RfDisplay> Displays { get; } = new();

    /// <summary>Sends one spectrum at the displays' own centre and span. Call it from any thread.</summary>
    /// <param name="levels">dB per bin, lowest frequency first. Copied before this returns.</param>
    public void Push(ReadOnlySpan<float> levels)
    {
        foreach (var display in Displays.Current()) display.Push(levels);
    }

    /// <summary>Sends one spectrum with the centre and span it was taken at. Call it from any thread.</summary>
    /// <param name="time">Null is now.</param>
    public void Push(ReadOnlySpan<float> levels, double centerHz, double spanHz, DateTime? time = null)
    {
        foreach (var display in Displays.Current()) display.Push(levels, centerHz, spanHz, time);
    }
}
