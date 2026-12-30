namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>How many take part in the session as the scheduler counts them (RFC 3550 section 6.3).</summary>
/// <param name="Members">Every source heard or sent from, this side's included.</param>
/// <param name="Senders">The sources that sent RTP within the last two intervals.</param>
/// <param name="WeSent">Whether this side is among the senders.</param>
internal readonly record struct RtcpMembership(int Members, int Senders, bool WeSent);
