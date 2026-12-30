using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Adaptation;

/// <summary>A packet a transport put on the wire.</summary>
/// <param name="Id">
/// The transport's identity for it, unique among the packets in flight and increasing in send order
/// (an RTP adapter numbers its sends; a QUIC adapter can use packet numbers).
/// </param>
/// <param name="Size">Its size on the wire, in bytes.</param>
/// <param name="SentAt">When it was sent, on the sender's monotonic clock.</param>
/// <param name="Class">What it carries.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SentPacket(long Id, int Size, TimeSpan SentAt, TrafficClass Class);
