using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>A media session with one peer.</summary>
[SuppressMessage(
    "Design",
    "CA1003",
    Justification = "The event hands over one value, and EventHandler<T> takes any type: a class around it would only be unwrapped again."
)]
public interface IMediaSession : IAsyncDisposable
{
    /// <summary>Raised when <see cref="State"/> changes.</summary>
    event EventHandler<TransportState>? StateChanged;

    /// <summary>
    /// Raised when the transport's circuit breaker opens, reduces or closes. Once open, media stays stopped
    /// until <see cref="TryResumeTransmission"/>.
    /// </summary>
    event EventHandler<CircuitBreakerState>? CircuitBreakerChanged;

    /// <summary>
    /// Raised for each received audio packet that carries its level (RFC 6464), on the receive thread:
    /// how loud the peer is without decoding, for meters and speaker detection.
    /// </summary>
    event EventHandler<AudioLevel>? AudioLevelReceived;

    /// <summary>
    /// Raised for each received timing frame once it is presented, with where its latency went from capture
    /// on: the sender times a frame every 200 ms and any unusually large one. Raised on the playout thread;
    /// a handler must return quickly.
    /// </summary>
    event EventHandler<VideoFrameTimingReport>? VideoFrameTimed;

    /// <summary>Gets a task that completes when media can flow and faults when the session fails to connect.</summary>
    Task Connected { get; }

    /// <summary>Gets where the transport's connection stands.</summary>
    TransportState State { get; }

    /// <summary>Gets the transport's counters and estimates: capacity, loss, recovery, the circuit breaker.</summary>
    TransportStatistics Transport { get; }

    /// <summary>Gets counters of the session's media.</summary>
    MediaSessionStatistics Statistics { get; }

    /// <summary>Gets the network path media takes, once one is chosen; null before then.</summary>
    MediaRoute? Route { get; }

    /// <summary>
    /// Gets or sets how much later received audio plays than its synced slot: the video output path's latency less
    /// the audio output's, so the two reach the viewer together. Negative plays audio earlier. Null, the
    /// default, takes it from the sinks' <c>OutputLatency</c> as they report it; a value overrides them.
    /// </summary>
    TimeSpan? AudioOutputOffset { get; set; }

    /// <summary>Starts negotiating over the session's signaling channel.</summary>
    /// <param name="cancellationToken">Cancels starting.</param>
    /// <returns>A task that completes once negotiation has started.</returns>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Resumes media after the circuit breaker stopped it, when the application has reason to think the
    /// problem passed; refused until as long as it took to trip has passed again.
    /// </summary>
    /// <returns>Whether media flows again.</returns>
    bool TryResumeTransmission();

    /// <summary>
    /// Asks the peer to keep the video it sends under a bit rate, or to stop limiting it, while the session
    /// runs: what <see cref="MediaSessionOptions.MaximumReceiveVideoBitsPerSecond"/> sets at the start.
    /// </summary>
    /// <param name="bitsPerSecond">The limit; null takes it back.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>False when the peer did not agree to such requests or no video arrives from it yet.</returns>
    ValueTask<bool> LimitReceivedVideoAsync(
        long? bitsPerSecond,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Finds the network path again from scratch, keeping the media session and its keys: for WebRTC an
    /// ICE restart. For when no known path works any more; a path that merely changed is followed without
    /// it.
    /// </summary>
    /// <param name="cancellationToken">Cancels the restart.</param>
    /// <returns>A task that completes once the restart has been signaled.</returns>
    Task RestartTransportAsync(CancellationToken cancellationToken = default);
}
