using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Congestion;

/// <summary>
/// What the peer allows this side to send: its description's bandwidth lines (RFC 9429 section 5.10), and its
/// temporary maximum bit rate requests (RFC 5104 section 4.2), which WebRTC endpoints support (RFC 8834 section
/// 5.1.6) where <c>ccm tmmbr</c> was agreed. A request is confirmed with a TMMBN. This side can ask the peer to
/// cap one of its streams the same way.
/// </summary>
/// <param name="channel">Sends requests and confirmations.</param>
/// <param name="streams">This side's streams.</param>
/// <param name="sections">Each stream's section.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class SendLimits(
    RtcpChannel channel,
    LocalStreams streams,
    StreamSections sections,
    ILogger logger
)
{
    private const string Feedback = "ccm tmmbr";

    // The overhead a request here counts in its limit: IPv4, UDP, RTP and the SRTP tag (RFC 5104 section 4.2.1.2).
    private const int RequestOverhead = 20 + 8 + 12 + 16;

    // RFC 5104 section 4.2.1.1: the largest bit rate the fields hold, which takes a limit back off.
    private const long NoLimit = 0x1FFFFL << 46;

    // A TMMBR or TMMBN with one entry (RFC 5104 section 4.2.1.1).
    private const int TmmbCapacity = 20;

    private readonly Lock _gate = new();
    private readonly Dictionary<uint, long> _requests = [];
    private SessionAgreement _agreement = SessionAgreement.None;
    private long _requested = long.MaxValue;

    /// <summary>Raised when the peer asked for another limit.</summary>
    public event EventHandler? Changed;

    /// <summary>Gets the description's limit; null for none.</summary>
    public long? Described => Volatile.Read(ref _agreement).SendLimitBitsPerSecond;

    /// <summary>Gets the lowest limit the peer's sources ask for; null for none.</summary>
    public long? Requested =>
        Interlocked.Read(ref _requested) is var limit and not long.MaxValue ? limit : null;

    /// <summary>An estimate within a limit, with the pacer's usual headroom above it for repairs.</summary>
    /// <param name="estimate">The estimate.</param>
    /// <param name="limit">The limit; <see cref="long.MaxValue"/> for none.</param>
    /// <returns>The estimate within it.</returns>
    public static CapacityEstimate Within(CapacityEstimate estimate, long limit) =>
        limit == long.MaxValue
            ? estimate
            : estimate with
            {
                TargetBitsPerSecond = Math.Min(estimate.TargetBitsPerSecond, limit),
                PacingBitsPerSecond = Math.Min(
                    estimate.PacingBitsPerSecond,
                    limit > long.MaxValue / 5 ? long.MaxValue : limit * 5 / 4
                ),
            };

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) => Volatile.Write(ref _agreement, agreement);

    /// <summary>Holds an estimate to the peer's limits.</summary>
    /// <param name="estimate">The estimate.</param>
    /// <returns>The estimate within them.</returns>
    public CapacityEstimate Cap(CapacityEstimate estimate) =>
        Within(estimate, Math.Min(Described ?? long.MaxValue, Interlocked.Read(ref _requested)));

    /// <summary>Asks the peer to keep one of its streams under a bit rate.</summary>
    /// <param name="mediaSsrc">The peer's stream.</param>
    /// <param name="bitsPerSecond">The limit; null takes it back.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>False when it was not agreed or nothing could be sent yet.</returns>
    public Task<bool> AskAsync(
        uint mediaSsrc,
        long? bitsPerSecond,
        CancellationToken cancellationToken
    )
    {
        if (!Volatile.Read(ref _agreement).Agrees(SdpMediaKind.Video, Feedback))
        {
            return Task.FromResult(false);
        }

        OutgoingRtcp packet = channel.BeginFeedback(TmmbCapacity);
        packet.Advance(
            RtcpFeedback.BuildTmmbr(
                packet.Free,
                sections.FeedbackSource(mediaSsrc),
                mediaSsrc,
                bitsPerSecond ?? NoLimit,
                RequestOverhead
            )
        );
        return channel.SendAsync(packet, "TMMBR", cancellationToken);
    }

    /// <summary>
    /// Takes a request from the peer: its entries for this side's streams set the requester's limit, the lowest of
    /// all requesters' caps what is sent, and the request is confirmed with the bounding set (section 4.2.2; with
    /// one peer the bounding set is its request).
    /// </summary>
    /// <param name="requester">The requesting source.</param>
    /// <param name="entries">The entries.</param>
    public void OnRequest(uint requester, List<TmmbEntry> entries)
    {
        if (!Volatile.Read(ref _agreement).Agrees(SdpMediaKind.Video, Feedback))
        {
            return;
        }

        long requested = long.MaxValue;
        int overhead = 0;
        bool ours = false;
        foreach (TmmbEntry entry in entries)
        {
            if (streams.Uses(entry.Ssrc))
            {
                requested = Math.Min(requested, entry.BitsPerSecond);
                overhead = entry.Overhead;
                ours = true;
            }
        }

        if (!ours)
        {
            return;
        }

        lock (_gate)
        {
            if (requested >= NoLimit)
            {
                _ = _requests.Remove(requester);
            }
            else
            {
                _requests[requester] = requested;
            }

            _ = Interlocked.Exchange(
                ref _requested,
                _requests.Count == 0 ? long.MaxValue : _requests.Values.Min()
            );
        }

        LogRequest(logger, requester, requested);
        Changed?.Invoke(this, EventArgs.Empty);
        OutgoingRtcp packet = channel.BeginFeedback(TmmbCapacity);
        packet.Advance(
            RtcpFeedback.BuildTmmbn(
                packet.Free,
                streams.ReportingSsrc,
                [new TmmbEntry(requester, requested, overhead)]
            )
        );
        _ = channel.SendAsync(packet, "TMMBN", CancellationToken.None);
    }

    [LoggerMessage(
        EventId = 1194,
        Level = LogLevel.Information,
        Message = "Source {Requester} asked for at most {BitsPerSecond} bit/s (TMMBR, RFC 5104 section 4.2.1)"
    )]
    private static partial void LogRequest(ILogger logger, uint requester, long bitsPerSecond);
}
