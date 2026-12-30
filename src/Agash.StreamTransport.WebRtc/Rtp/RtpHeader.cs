using System.Buffers.Binary;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>The parsed RTP header fields (RFC 3550 section 5.1) and the extension values read with them.</summary>
/// <param name="Marker">The marker bit.</param>
/// <param name="PayloadType">The payload type (7 bits).</param>
/// <param name="SequenceNumber">The RTP sequence number.</param>
/// <param name="Timestamp">The RTP timestamp.</param>
/// <param name="Ssrc">The synchronization source identifier.</param>
/// <param name="Extensions">The values of the negotiated extensions the packet carries.</param>
public readonly record struct RtpHeader(
    bool Marker,
    byte PayloadType,
    ushort SequenceNumber,
    uint Timestamp,
    uint Ssrc,
    RtpExtensionValues Extensions = default
)
{
    /// <summary>The abs-capture-time as a UQ32.32 NTP timestamp, when the packet carries it.</summary>
    public ulong? AbsoluteCaptureTimeNtp => Extensions.AbsoluteCaptureTimeNtp;

    /// <summary>
    /// The media section the packet's stream was associated with on receipt (RFC 9143 section 9.2); null
    /// on a packet not received through a <see cref="PeerConnection"/>.
    /// </summary>
    public string? Mid { get; init; }
}
