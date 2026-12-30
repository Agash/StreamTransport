using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Adaptation;

/// <summary>
/// The IP traffic class byte of a datagram (the IPv4 TOS or IPv6 Traffic Class field): its Differentiated
/// Services codepoint in the upper six bits and its ECN codepoint in the lower two (RFC 2474, RFC 3168).
/// </summary>
/// <param name="DiffServ">The DSCP.</param>
/// <param name="Ecn">The ECN codepoint.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct IpMarking(
    DiffServCodepoint DiffServ,
    EcnCodepoint Ecn = EcnCodepoint.NotEct
)
{
    /// <summary>Gets the field's value.</summary>
    public byte Value => (byte)(((byte)DiffServ << 2) | ((byte)Ecn & 0x03));

    /// <summary>The marking a traffic class byte holds.</summary>
    /// <param name="trafficClass">The byte.</param>
    /// <returns>The marking.</returns>
    public static IpMarking FromTrafficClass(byte trafficClass) =>
        new((DiffServCodepoint)(trafficClass >> 2), (EcnCodepoint)(trafficClass & 0x03));

    /// <summary>
    /// The DSCP RFC 8837 table 1 gives a packet of an interactive WebRTC session: audio expedited; video
    /// assured, and its repairs and probes at the class's highest drop precedence, so a congested hop drops
    /// them before the media.
    /// </summary>
    /// <param name="traffic">What the packet carries.</param>
    /// <param name="priority">The application's priority for the flow.</param>
    /// <returns>The codepoint.</returns>
    public static DiffServCodepoint DiffServFor(TrafficClass traffic, NetworkPriority priority) =>
        priority switch
        {
            NetworkPriority.VeryLow => DiffServCodepoint.LowerEffort,
            NetworkPriority.Low => DiffServCodepoint.Default,
            _ when traffic == TrafficClass.Audio => DiffServCodepoint.Expedited,
            _ when traffic is TrafficClass.Repair or TrafficClass.Probe => DiffServCodepoint.Af43,
            NetworkPriority.High => DiffServCodepoint.Af41,
            _ => DiffServCodepoint.Af42,
        };
}
