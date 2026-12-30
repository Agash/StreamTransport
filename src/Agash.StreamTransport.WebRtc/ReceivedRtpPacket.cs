using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc;

/// <summary>A received, decrypted RTP packet.</summary>
/// <param name="Header">Its header.</param>
/// <param name="Payload">
/// Its payload in the transport's reused receive buffer: valid while the handler runs, copied to keep it.
/// </param>
public readonly record struct ReceivedRtpPacket(RtpHeader Header, ReadOnlyMemory<byte> Payload);
