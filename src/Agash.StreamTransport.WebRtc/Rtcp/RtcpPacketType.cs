using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>RTCP packet types (RFC 3550 §6 and the AVPF/feedback extensions).</summary>
public enum RtcpPacketType : byte
{
    /// <summary>Sender Report (RFC 3550 §6.4.1).</summary>
    SenderReport = 200,

    /// <summary>Receiver Report (RFC 3550 §6.4.2).</summary>
    ReceiverReport = 201,

    /// <summary>Source Description.</summary>
    SourceDescription = 202,

    /// <summary>Goodbye.</summary>
    Goodbye = 203,

    /// <summary>Transport-layer feedback (RFC 4585) - NACK, and RFC 8888 congestion control feedback.</summary>
    TransportFeedback = 205,

    /// <summary>Payload-specific feedback (RFC 4585) - PLI, FIR.</summary>
    PayloadFeedback = 206,
}
