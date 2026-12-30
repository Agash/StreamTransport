using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// Keyframe requests both ways: a Picture Loss Indication (RFC 4585 section 6.3.1) where it was agreed, else a Full
/// Intra Request (RFC 5104 section 4.3.1).
/// </summary>
/// <param name="channel">Sends the requests.</param>
/// <param name="streams">This side's streams.</param>
/// <param name="sections">Each stream's section.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class KeyframeRequests(
    RtcpChannel channel,
    LocalStreams streams,
    StreamSections sections,
    ILogger logger
)
{
    // The longer of the two requests, a FIR with one entry.
    private const int Capacity = 20;

    // RFC 5104 section 4.3.1.2: a FIR with a new command sequence number from a requester asks for a decoder refresh
    // point; a repeated number is a retransmission of a request already served.
    private readonly Dictionary<(uint Requester, uint Target), byte> _served = [];
    private SessionAgreement _agreement = SessionAgreement.None;

    // RFC 5104 section 4.3.1.1: the command sequence number, one higher per new request.
    private int _sequence;
    private long _sent;

    /// <summary>Raised when the peer asks for a keyframe of one of this side's streams.</summary>
    public event EventHandler<uint>? Requested;

    /// <summary>Gets how many requests this side sent.</summary>
    public long Sent => Interlocked.Read(ref _sent);

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) => Volatile.Write(ref _agreement, agreement);

    /// <summary>
    /// Asks the peer for a keyframe. A failed request is logged, and the next decode failure asks again.
    /// </summary>
    /// <param name="mediaSsrc">The peer's stream.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>Whether it went out.</returns>
    public Task<bool> AskAsync(uint mediaSsrc, CancellationToken cancellationToken)
    {
        // RFC 4585 section 4.2: only feedback the description agreed is sent; with neither, the peer cannot be asked.
        SessionAgreement agreement = Volatile.Read(ref _agreement);
        bool pli = agreement.Agrees(SdpMediaKind.Video, "nack pli");
        if (!pli && !agreement.Agrees(SdpMediaKind.Video, "ccm fir"))
        {
            LogNotAgreed(logger, mediaSsrc);
            return Task.FromResult(false);
        }

        OutgoingRtcp packet = channel.BeginFeedback(Capacity);
        uint source = sections.FeedbackSource(mediaSsrc);
        packet.Advance(
            pli
                ? RtcpFeedback.BuildPli(packet.Free, source, mediaSsrc)
                : RtcpFeedback.BuildFir(
                    packet.Free,
                    source,
                    mediaSsrc,
                    (byte)Interlocked.Increment(ref _sequence)
                )
        );
        _ = Interlocked.Increment(ref _sent);
        return channel.SendAsync(packet, pli ? "PLI" : "FIR", cancellationToken);
    }

    /// <summary>Takes a Picture Loss Indication.</summary>
    /// <param name="mediaSsrc">The stream it names.</param>
    public void OnPictureLoss(uint mediaSsrc) => Requested?.Invoke(this, mediaSsrc);

    /// <summary>Takes a Full Intra Request. Not thread-safe: packets arrive one at a time.</summary>
    /// <param name="requester">The requesting source.</param>
    /// <param name="requests">The streams it names, each with its command sequence number.</param>
    public void OnFullIntra(uint requester, List<(uint TargetSsrc, byte Sequence)> requests)
    {
        foreach ((uint target, byte sequence) in requests)
        {
            if (
                streams.Uses(target)
                && !(_served.TryGetValue((requester, target), out byte last) && last == sequence)
            )
            {
                _served[(requester, target)] = sequence;
                Requested?.Invoke(this, target);
            }
        }
    }

    [LoggerMessage(
        EventId = 1181,
        Level = LogLevel.Information,
        Message = "No keyframe request sent for {Ssrc}: the description agreed neither PLI nor FIR"
    )]
    private static partial void LogNotAgreed(ILogger logger, uint ssrc);
}
