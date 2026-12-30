using Agash.StreamTransport.WebRtc.Congestion;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// SSRC collisions (RFC 3550 section 8.2, RFC 5576 section 5), which WebRTC endpoints detect and resolve
/// (RFC 8834 section 4.8): the peer sends RTP, or a sender or receiver report, from one of this side's SSRCs,
/// or names one in its description. This side then says goodbye on that SSRC and goes on with a new one, and
/// its descriptions name the new one with the old as <c>previous-ssrc</c> (RFC 5576 section 6.2).
/// </summary>
/// <param name="streams">This side's streams.</param>
/// <param name="sources">The session's sources.</param>
/// <param name="breakers">The streams' circuit breakers.</param>
/// <param name="sections">Each stream's section.</param>
/// <param name="channel">Sends the goodbye.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class SsrcCollisions(
    LocalStreams streams,
    RtpSources sources,
    StreamBreakers breakers,
    StreamSections sections,
    RtcpChannel channel,
    ILogger logger
)
{
    private SdpDescription? _remote;

    /// <summary>Raised when a collision made this side change one of its SSRCs.</summary>
    public event EventHandler<LocalSsrcChange>? Resolved;

    /// <summary>
    /// Takes a description of the peer's: an SSRC it names is not used here, and two signalled sources that
    /// collide are acted on at once (RFC 5576 section 5).
    /// </summary>
    /// <param name="remote">The description.</param>
    public void Avoid(SdpDescription remote)
    {
        Volatile.Write(ref _remote, remote);
        foreach (SdpMediaDescription media in remote.Media)
        {
            foreach (uint? ssrc in (uint?[])[media.Ssrc, media.RtxSsrc, media.FecSsrc])
            {
                if (ssrc is { } signalled)
                {
                    Check(signalled, "the peer's description names it");
                }
            }
        }
    }

    /// <summary>Resolves a collision when an SSRC the peer uses is one of this side's.</summary>
    /// <param name="ssrc">The SSRC the peer uses.</param>
    /// <param name="reason">How it uses it, for the log.</param>
    public void Check(uint ssrc, string reason)
    {
        if (!streams.Uses(ssrc) || !streams.TryReplace(ssrc, IsRemote, out uint replacement))
        {
            return;
        }

        sources.Forget(ssrc);
        breakers.Forget(ssrc);
        sections.OnLocalSsrcChanged();
        LogCollision(logger, ssrc, replacement, reason);

        // A BYE for the SSRC left behind (RFC 3550 section 6.6).
        OutgoingRtcp packet = channel.BeginFeedback(8);
        packet.Advance(RtcpSourceDescription.WriteGoodbye(packet.Free, [ssrc]));
        _ = channel.SendAsync(packet, "BYE", CancellationToken.None);
        Resolved?.Invoke(this, new LocalSsrcChange(ssrc, replacement));
    }

    [LoggerMessage(
        EventId = 1196,
        Level = LogLevel.Warning,
        Message = "SSRC {Ssrc} collided ({Reason}); sending from {Replacement} (RFC 3550 section 8.2)"
    )]
    private static partial void LogCollision(
        ILogger logger,
        uint ssrc,
        uint replacement,
        string reason
    );

    // An SSRC the peer has signalled or sent from.
    private bool IsRemote(uint ssrc) =>
        (
            Volatile
                .Read(ref _remote)
                ?.Media.Any(m => m.Ssrc == ssrc || m.RtxSsrc == ssrc || m.FecSsrc == ssrc)
            ?? false
        ) || sources.HasHeard(ssrc);
}
