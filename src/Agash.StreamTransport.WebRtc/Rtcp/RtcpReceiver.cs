using Agash.StreamTransport.WebRtc.Congestion;
using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// Opens the peer's control packets and hands each element of a compound, which may carry several for different SSRCs
/// (RFC 8108), to what answers it. Not thread-safe: the ICE agent delivers one datagram at a time.
/// </summary>
/// <param name="core">What the connection shares.</param>
/// <param name="sources">The session's sources.</param>
/// <param name="breakers">The circuit breakers, which feedback keeps closed.</param>
/// <param name="keyframes">Keyframe requests.</param>
/// <param name="retransmitter">Answers NACKs.</param>
/// <param name="limits">Bit rate requests.</param>
/// <param name="reporter">Sender and receiver reports.</param>
/// <param name="collisions">SSRC collisions.</param>
/// <param name="congestion">Congestion feedback; null when nothing consumes it.</param>
internal sealed class RtcpReceiver(
    ConnectionCore core,
    RtpSources sources,
    StreamBreakers breakers,
    KeyframeRequests keyframes,
    Retransmitter retransmitter,
    SendLimits limits,
    RtcpReporter reporter,
    SsrcCollisions collisions,
    CongestionControl? congestion
)
{
    // A compound's entries, reused from one packet to the next.
    private readonly List<ushort> _lost = [];
    private readonly List<(uint TargetSsrc, byte Sequence)> _intra = [];
    private readonly List<TmmbEntry> _limits = [];
    private readonly Func<uint, bool> _isOwn = ssrc =>
        core.Streams.Uses(ssrc) || sources.HasSent(ssrc);

    /// <summary>Takes a datagram.</summary>
    /// <param name="datagram">The datagram, opened in place.</param>
    public void Receive(Span<byte> datagram)
    {
        if (!core.Secure.TryUnprotect(datagram, rtcp: true, out int length))
        {
            return;
        }

        ReadOnlySpan<byte> rtcp = datagram[..length];
        if (RtcpTimeoutFeedback.Resets(rtcp, _isOwn))
        {
            breakers.OnFeedback();
        }

        foreach (RtcpElement element in RtcpCompound.Enumerate(rtcp))
        {
            OnFeedback(element);
        }

        congestion?.OnFeedback(rtcp);
        if (reporter.OnReceived(rtcp, datagram.Length) is { } colliding)
        {
            collisions.Check(colliding, "the peer reports from it");
        }
    }

    private void OnFeedback(in RtcpElement element)
    {
        _lost.Clear();
        _intra.Clear();
        _limits.Clear();
        if (RtcpFeedback.TryReadPli(element, out uint lossy))
        {
            keyframes.OnPictureLoss(lossy);
        }
        else if (RtcpFeedback.TryReadNack(element, out uint repaired, _lost))
        {
            retransmitter.OnNack(repaired, _lost);
        }
        else if (RtcpFeedback.TryReadFir(element, out uint requester, _intra))
        {
            keyframes.OnFullIntra(requester, _intra);
        }
        else if (RtcpFeedback.TryReadTmmbr(element, out uint limiter, _limits))
        {
            limits.OnRequest(limiter, _limits);
        }
    }
}
