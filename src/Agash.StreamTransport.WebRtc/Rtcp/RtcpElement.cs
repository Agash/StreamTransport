namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>One packet within an RTCP compound packet (RFC 3550 §6.1), borrowed from the source buffer.</summary>
internal readonly ref struct RtcpElement(
    RtcpPacketType packetType,
    int reportCount,
    ReadOnlySpan<byte> body
)
{
    /// <summary>Gets the packet type.</summary>
    public RtcpPacketType PacketType { get; } = packetType;

    /// <summary>Gets the report count / feedback-message-type field (the low 5 bits of the first octet).</summary>
    public int ReportCount { get; } = reportCount;

    /// <summary>Gets the packet body after the 4-octet RTCP header.</summary>
    public ReadOnlySpan<byte> Body { get; } = body;
}
