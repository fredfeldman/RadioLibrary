namespace RadioLibrary.Satellites;

/// <summary>What a satellite sends again on another frequency: a range of them, or just one.</summary>
/// <param name="Name">Such as "Linear, SSB and CW".</param>
/// <param name="DownlinkLow">In Hz.</param>
/// <param name="DownlinkHigh">In Hz. The same as the low one for FM.</param>
/// <param name="UplinkLow">In Hz.</param>
/// <param name="UplinkHigh">In Hz.</param>
/// <param name="IsInverting">The highest of the uplink comes out as the lowest, and LSB as USB. Most linear ones do that, as the Doppler shift is less then.</param>
public sealed record Transponder(string Name, double DownlinkLow, double DownlinkHigh, double UplinkLow, double UplinkHigh, bool IsInverting = false)
{
    /// <summary>In Hz, both as the satellite has them, without Doppler shift.</summary>
    public double UplinkFor(double downlink) => IsInverting ? UplinkHigh - (downlink - DownlinkLow) : UplinkLow + (downlink - DownlinkLow);

    /// <summary>In Hz, both as the satellite has them, without Doppler shift.</summary>
    public double DownlinkFor(double uplink) => IsInverting ? DownlinkLow + (UplinkHigh - uplink) : DownlinkLow + (uplink - UplinkLow);

    /// <summary>In Hz, where to transmit to hear oneself on the frequency that the receiver is tuned to.</summary>
    /// <param name="receiving">In Hz, as the receiver shows it.</param>
    public double TransmitFor(double receiving, Look look)
    {
        ArgumentNullException.ThrowIfNull(look);
        // What the satellite sends, by turning the shift back.
        return look.Transmit(UplinkFor(receiving / look.Receive(1)));
    }
}
