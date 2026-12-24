using System.Windows.Media;

namespace RadioLibrary;

/// <summary>A named frequency, drawn as a line: a bookmark, a spot, a second receiver.</summary>
/// <param name="Frequency">In Hz.</param>
/// <param name="Brush">Null takes <see cref="RfDisplay.MarkerBrush"/>.</param>
public sealed record RfMarker(double Frequency, string Label = "", Brush? Brush = null);

/// <summary>A named range, drawn as a tinted area: a band plan entry, a channel, a transponder.</summary>
/// <param name="Start">In Hz.</param>
/// <param name="Stop">In Hz.</param>
/// <param name="Brush">Null takes <see cref="RfDisplay.BandBrush"/>.</param>
public sealed record RfBand(double Start, double Stop, string Label = "", Brush? Brush = null);
