using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// Carries one session's media between two peers: negotiates over a signaling channel, then sends encoded
/// frames and hands over received ones. It adapts to the path itself (pacing, congestion control, loss
/// recovery) and reports the capacity the media should fit.
/// </summary>
[SuppressMessage(
    "Design",
    "CA1003",
    Justification = "The event hands over one value, and EventHandler<T> takes any type: a class around it would only be unwrapped again."
)]
public interface IMediaTransport : IAsyncDisposable
{
    /// <summary>Raised when <see cref="State"/> changes.</summary>
    event EventHandler<TransportState>? StateChanged;

    /// <summary>Raised when the capacity changes.</summary>
    event EventHandler<CapacityEstimate>? CapacityChanged;

    /// <summary>Raised when the peer asks for a keyframe.</summary>
    event EventHandler? KeyframeRequested;

    /// <summary>Raised when the circuit breaker opens, reduces or closes.</summary>
    event EventHandler<CircuitBreakerState>? CircuitBreakerChanged;

    /// <summary>Gets where the connection stands.</summary>
    TransportState State { get; }

    /// <summary>Gets the path's capacity now.</summary>
    CapacityEstimate Capacity { get; }

    /// <summary>Gets the network path media takes, once one is chosen.</summary>
    MediaRoute? Route { get; }

    /// <summary>Gets counters and estimates.</summary>
    TransportStatistics Statistics { get; }

    /// <summary>
    /// Negotiates the offer with the peer and connects; completes with what was agreed once media can
    /// flow, and faults when the connection fails first.
    /// </summary>
    /// <param name="offer">What this side offers.</param>
    /// <param name="receiver">Where received media goes.</param>
    /// <param name="cancellationToken">Cancels connecting.</param>
    /// <returns>What both sides agreed.</returns>
    Task<NegotiatedMedia> ConnectAsync(
        MediaOffer offer,
        IReceivedMediaConsumer receiver,
        CancellationToken cancellationToken = default
    );

    /// <summary>The bytes sent so far in a traffic class, for the media-rate allocator.</summary>
    /// <param name="trafficClass">The class.</param>
    /// <returns>The bytes.</returns>
    long SentBytes(TrafficClass trafficClass);

    /// <summary>Sends an encoded video frame; dropped when the transport cannot send yet.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="capture">
    /// When it was captured, on this side's wall clock; null when its time is only when it was observed,
    /// which is then not passed off as a capture time and the receiver aligns the stream from its reports.
    /// </param>
    /// <param name="timing">The frame's encode timing, when it is a timing frame.</param>
    /// <returns>Whether it was queued to send.</returns>
    bool TrySendVideo(in EncodedVideoFrame frame, NtpTime? capture, FrameSendTiming? timing);

    /// <summary>Sends an encoded audio packet; dropped when the transport cannot send yet.</summary>
    /// <param name="frame">The packet.</param>
    /// <param name="capture">
    /// When its first sample was captured, on this side's wall clock; null when its time is only when it
    /// was observed.
    /// </param>
    /// <returns>Whether it was queued to send.</returns>
    bool TrySendAudio(in EncodedAudioFrame frame, NtpTime? capture);

    /// <summary>Asks the peer for a keyframe; requests in quick succession are combined.</summary>
    void RequestKeyframe();

    /// <summary>
    /// Asks the peer to keep the video it sends under a bit rate, or to stop limiting it, while the session
    /// runs (TMMBR, RFC 5104 section 4.2.1).
    /// </summary>
    /// <param name="bitsPerSecond">The limit; null takes it back.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>False when the peer did not agree to such requests or no video arrives from it yet.</returns>
    ValueTask<bool> RequestReceiveLimitAsync(
        long? bitsPerSecond,
        CancellationToken cancellationToken = default
    );

    /// <summary>Resumes media after the circuit breaker opened, when that is allowed yet.</summary>
    /// <returns>Whether media flows again.</returns>
    bool TryResume();

    /// <summary>
    /// Finds the network path again from scratch, keeping the session and its keys: for WebRTC an ICE
    /// restart, with fresh credentials and candidates exchanged over signaling. For when no known path
    /// works any more; a path that merely changed is followed without it.
    /// </summary>
    /// <param name="cancellationToken">Cancels the restart.</param>
    /// <returns>A task that completes once the restart has been signaled.</returns>
    Task RestartAsync(CancellationToken cancellationToken = default);
}
