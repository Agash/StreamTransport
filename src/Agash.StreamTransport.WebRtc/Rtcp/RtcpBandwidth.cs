using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// RTCP's share of the session (RFC 3550 section 6.2, RFC 3556): bytes per second for every participant's
/// RTCP together, and the fraction of it kept for active senders.
/// </summary>
/// <param name="BytesPerSecond">The RTCP bandwidth.</param>
/// <param name="SenderFraction">The senders' share, 0 to 1.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct RtcpBandwidth(double BytesPerSecond, double SenderFraction)
{
    // RFC 3550 section 6.2 and RFC 3556 section 3: RTCP is 5% of the session, a quarter of it the senders'.
    private const double RtcpFraction = 0.05;
    private const double DefaultSenderFraction = 0.25;

    /// <summary>
    /// The RTCP bandwidth of a session (RFC 3556 sections 2 and 3): RS plus RR when both are given;
    /// otherwise 5% of the session bandwidth, a missing RS or RR being the rest of it, and RS a quarter
    /// when neither is given.
    /// </summary>
    /// <param name="sessionBitsPerSecond">The session bandwidth.</param>
    /// <param name="senders">RS, in bits per second, when signalled.</param>
    /// <param name="receivers">RR, in bits per second, when signalled.</param>
    /// <returns>The bandwidth.</returns>
    public static RtcpBandwidth From(long sessionBitsPerSecond, long? senders, long? receivers)
    {
        double total =
            senders is { } s && receivers is { } r ? s + r : sessionBitsPerSecond * RtcpFraction;
        double rs = senders
            ?? (
                receivers is { } given ? Math.Max(0, total - given) : total * DefaultSenderFraction
            );
        return total <= 0 ? new(0, 0) : new(total / 8, Math.Clamp(rs / total, 0, 1));
    }
}
