using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>Reassembles encoded frames from the RTP payloads of one receive stream, fed in sequence order.</summary>
public interface IRtpDepacketizer : IDisposable
{
    /// <summary>
    /// Pushes one payload. When it completes a frame (the marker bit, or a format with one frame per
    /// packet) returns true with the frame, which the caller owns and disposes.
    /// </summary>
    /// <param name="payload">The payload, borrowed for this call.</param>
    /// <param name="marker">The RTP marker bit.</param>
    /// <param name="frame">The completed frame when the method returns true.</param>
    /// <returns>True when a frame completed.</returns>
    bool TryPush(ReadOnlySpan<byte> payload, bool marker, out EncodedFrameBuffer frame);
}
