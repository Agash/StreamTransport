using System.Buffers;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>Depacketizes a format whose frames each travel whole in one RTP payload.</summary>
internal sealed class SingleFrameDepacketizer : IRtpDepacketizer
{
    /// <inheritdoc/>
    public bool TryPush(ReadOnlySpan<byte> payload, bool marker, out EncodedFrameBuffer frame)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(payload.Length, 1));
        payload.CopyTo(buffer);
        frame = new EncodedFrameBuffer(buffer, payload.Length);
        return true;
    }

    /// <inheritdoc/>
    public void Dispose() { }
}
