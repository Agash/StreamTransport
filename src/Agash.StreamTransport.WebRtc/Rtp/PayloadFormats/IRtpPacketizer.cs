using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>Splits encoded frames into RTP payloads for one send stream.</summary>
public interface IRtpPacketizer
{
    /// <summary>
    /// Splits one encoded frame into RTP payloads, written into <paramref name="writer"/> after resetting
    /// it. The caller sets the RTP marker bit on the last payload.
    /// </summary>
    /// <param name="frame">The encoded frame.</param>
    /// <param name="maxPayloadSize">
    /// The largest RTP payload in bytes, which follows the path MTU and so can change between frames.
    /// </param>
    /// <param name="writer">Reusable payload storage.</param>
    void Packetize(ReadOnlySpan<byte> frame, int maxPayloadSize, RtpPayloadWriter writer);
}
