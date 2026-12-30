using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>What a stream of this side's has sent, as its sender report says it (RFC 3550 section 6.4.1).</summary>
/// <param name="ClockRate">Its RTP clock rate.</param>
/// <param name="Packets">The packets.</param>
/// <param name="Octets">The payload octets.</param>
/// <param name="RtpTimestamp">The newest packet's RTP timestamp.</param>
/// <param name="SentAt">When that packet left, in microseconds.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SentStream(
    int ClockRate,
    long Packets,
    long Octets,
    uint RtpTimestamp,
    long SentAt
)
{
    /// <summary>The RTP timestamp that corresponds to a later instant.</summary>
    /// <param name="now">The instant, in microseconds.</param>
    /// <returns>The timestamp.</returns>
    public uint TimestampAt(long now) =>
        RtpTimestamp + (uint)((now - SentAt) * ClockRate / 1_000_000);
}
