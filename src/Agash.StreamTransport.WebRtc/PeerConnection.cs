using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Srtp;
using Dtls.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// A point-to-point WebRTC peer connection behind a JSEP-style offer/answer surface (RFC 9429). One BUNDLE transport
/// carries all media (rtcp-mux), over ICE and DTLS-SRTP. Media is paced and sent with <see cref="TrySendRtp"/> and
/// surfaced via <see cref="RtpReceived"/>.
/// </summary>
/// <remarks>
/// It holds the connection's state and joins its parts: descriptions, the ICE path, the DTLS-SRTP transport and the RTP
/// session.
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1003",
    Justification = "The event hands over one value, and EventHandler<T> takes any type: a class around it would only be unwrapped again."
)]
[SuppressMessage(
    "Maintainability",
    "CA1506",
    Justification = "The connection's public surface: it joins the parts that do the work and names the types callers exchange with them."
)]
public sealed partial class PeerConnection : IAsyncDisposable
{
    private readonly WebRtcMetrics _metrics;
    private readonly ILogger _logger;
    private readonly ConnectionClock _clock;
    private readonly IceSession _ice;
    private readonly DtlsNegotiation _dtls;
    private readonly DtlsSrtpTransport _secure;
    private readonly SessionNegotiator _negotiator;
    private readonly RtpSession _rtp;
    private readonly ConnectAttempt _attempt;

    // Taken by the close first: no timer starts any more after it.
    private readonly Lock _lifecycle = new();

    // Completes once the first close is through; a later one waits for it.
    private readonly TaskCompletionSource _closed = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private SdpDescription? _remote;
    private int _state = (int)PeerConnectionState.New;
    private int _handshakeStarted;
    private bool _closing;

    // Whether ICE had connected, and whether a restart this side made or the peer asked for is under way, so checking
    // again reads as a lost path only when neither explains it.
    private volatile bool _iceWasConnected;
    private volatile bool _restarting;

    /// <summary>Initializes a new instance of the <see cref="PeerConnection"/> class: creates a peer connection.</summary>
    /// <param name="options">The media and ICE configuration.</param>
    /// <param name="certificate">The certificate its DTLS handshake authenticates with; not disposed by it.</param>
    /// <param name="loggerFactory">Optional logging.</param>
    /// <param name="controller">
    /// Optional send-side congestion controller. When supplied, inbound RFC 8888 feedback drives it and the
    /// resulting <see cref="CapacityChanged"/> estimates retune the encoder/pacer; when null, only
    /// receive-side feedback generation runs.
    /// </param>
    /// <param name="timeProvider">
    /// The clock behind ICE pacing and consent, congestion feedback and retransmission timing; the system's
    /// when null.
    /// </param>
    /// <param name="meterFactory">Where the metrics' meter comes from (<see cref="WebRtcDiagnostics.MeterName"/>); one shared meter when null.</param>
    public PeerConnection(
        PeerConnectionOptions options,
        RtcCertificate certificate,
        ILoggerFactory? loggerFactory = null,
        ICongestionController? controller = null,
        TimeProvider? timeProvider = null,
        IMeterFactory? meterFactory = null
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(certificate);
        loggerFactory ??= NullLoggerFactory.Instance;
        TimeProvider time = timeProvider ?? TimeProvider.System;
        _logger = loggerFactory.CreateLogger<PeerConnection>();
        _metrics = WebRtcMetrics.For(meterFactory);
        _clock = new ConnectionClock(time);
        _ice = new IceSession(options, loggerFactory, time, meterFactory);
        _attempt = new ConnectAttempt(time, _metrics, _ice);
        _dtls = new DtlsNegotiation(certificate, _logger);
        _secure = new DtlsSrtpTransport(time, loggerFactory, _logger);

        string cname = Convert.ToBase64String(RandomNumberGenerator.GetBytes(12));
        var streams = new LocalStreams(options.Media);

        // A sender that marks must respond to CE, which takes a controller.
        SdpEcnCapability? ecn = EcnNegotiation.Local(
            controller is null
                ? EcnSupport.None
                : (options.SocketFactory ?? new UdpIceSocketFactory()).Ecn
        );
        _negotiator = new SessionNegotiator(
            options,
            streams,
            _dtls,
            new SdpSectionBuilder(options, streams, _ice, _dtls, cname, ecn),
            ecn,
            _logger
        );
        _rtp = new RtpSession(
            new ConnectionCore(options, _clock, streams, _ice, _secure, _metrics, _logger, cname),
            controller,
            loggerFactory
        );
        RelayEvents();
        _metrics.ConnectionsActive.Add(1);
    }

    /// <summary>Raised for each gathered local ICE candidate (trickle it to the peer via signaling).</summary>
    public event EventHandler<IceCandidate>? LocalIceCandidate;

    /// <summary>Raised when the connection state changes.</summary>
    public event EventHandler<PeerConnectionState>? StateChanged;

    /// <summary>
    /// Raised for each received, decrypted RTP packet (header + payload). The payload is a borrowed slice of
    /// the transport's reused receive buffer, valid only for the synchronous duration of the handler - copy
    /// it if you keep it (a depacketizer that assembles a frame already does). Zero-copy by design.
    /// </summary>
    public event EventHandler<ReceivedRtpPacket>? RtpReceived;

    /// <summary>Raised when the peer requests a keyframe (PLI/FIR) for the given media SSRC.</summary>
    public event EventHandler<uint>? KeyframeRequested;

    /// <summary>
    /// Raised when consent to the path media used was lost and no other path is up (RFC 7675), or its local address
    /// went and no other has reached the peer in the time consent lasts. The
    /// credentials in use cannot reach the peer again, so it takes an ICE restart (<see cref="RestartIce"/>,
    /// offered to the peer) to carry on; without one the connection fails after
    /// <see cref="IceTimings.FailureTimeout"/>.
    /// </summary>
    public event EventHandler? ConnectivityLost;

    /// <summary>
    /// Raised when a new DTLS association has replaced the old one and media runs on its keys
    /// (RFC 8842 section 5).
    /// </summary>
    public event EventHandler<SrtpProtectionProfile>? DtlsAssociationRenewed;

    /// <summary>
    /// Raised when a collision made this side change one of its SSRCs, with the old and the new one. The
    /// next description this side writes names the new one; an application that can renegotiate sends one
    /// (RFC 5576 section 5 recommends it).
    /// </summary>
    public event EventHandler<LocalSsrcChange>? LocalSsrcChanged;

    /// <summary>
    /// Raised for each sender report from the peer, with the source, its NTP timestamp and the RTP
    /// timestamp that corresponds to it (RFC 3550 section 6.4.1): the mapping a receiver aligns a stream's
    /// RTP clock to the sender's wall clock with, when packets carry no capture time.
    /// </summary>
    public event EventHandler<ReceivedSenderReport>? SenderReportReceived;

    /// <summary>
    /// Raised when the congestion controller produces a new estimate. The connection's pacer has already
    /// followed it; the media layer retunes the encoder from it. Never raised without a controller.
    /// </summary>
    public event EventHandler<CapacityEstimate>? CapacityChanged;

    /// <summary>Raised when the connection's circuit breaker state changes, with the reason.</summary>
    public event EventHandler<CircuitBreakerChange>? CircuitBreakerChanged;

    /// <summary>Raised when the path's ECN validation state changes.</summary>
    public event EventHandler<EcnState>? EcnStateChanged;

    /// <summary>Raised with the new size when <see cref="MaximumDatagramSize"/> changes.</summary>
    public event EventHandler<int>? MaximumDatagramSizeChanged;

    /// <summary>Gets the current connection state.</summary>
    public PeerConnectionState State => (PeerConnectionState)Volatile.Read(ref _state);

    /// <summary>
    /// Gets the negotiated media per section, available once offer/answer completes (after <see cref="CreateAnswer"/>
    /// on the answerer, or <see cref="SetRemoteDescription"/> with an answer on the offerer). The media layer
    /// reads the agreed codec + payload type + send SSRC from here.
    /// </summary>
    public ImmutableArray<NegotiatedMediaInfo> NegotiatedMedia => _rtp.Agreement.Media;

    /// <summary>Gets the local DTLS certificate fingerprint (advertised in offers/answers).</summary>
    public DtlsFingerprint LocalFingerprint => _dtls.Certificate.Fingerprint;

    /// <summary>Gets the path media takes, once ICE has selected one; null before and during a recovery.</summary>
    public IcePath? SelectedPath => _ice.SelectedPath;

    /// <summary>
    /// Gets the most this side may send in total, in bits per second, as the peer's description limits it: its
    /// <c>b=CT</c>, or the sum of its limits on the sections this side sends when each has one. Null for no
    /// limit. The capacity estimate this side raises never exceeds it.
    /// </summary>
    public long? SendLimitBitsPerSecond => _rtp.Limits.Described;

    /// <summary>
    /// Gets the most the peer last asked this side to send with TMMBR, in bits per second; null when it has not
    /// asked or has taken its request back.
    /// </summary>
    public long? PeerRequestedLimitBitsPerSecond => _rtp.Limits.Requested;

    /// <summary>
    /// Gets the round trip the peer's reception reports measured against this endpoint's sender reports
    /// (RFC 3550 section 6.4.1), or zero before one arrived.
    /// </summary>
    public TimeSpan ReportedRoundTripTime => _rtp.Reporter.RoundTrip;

    /// <summary>
    /// Gets this side's wall clock less the peer's, from the peer's sender reports: each report's NTP time
    /// against when it arrived, less half the round trip (RFC 3550 section 6.4.1, as libwebrtc's remote NTP
    /// time estimator does), the median of the last few. Null before a report has arrived.
    /// </summary>
    public TimeSpan? SenderClockOffset => _rtp.Reporter.PeerClock.Offset;

    /// <summary>Gets the controller's latest estimate, or a zero estimate when no controller is attached.</summary>
    public CapacityEstimate CurrentCapacity => _rtp.Congestion?.Current ?? default;

    /// <summary>
    /// Gets a snapshot of the transport's loss-recovery counters (lifetime totals): primary RTP packets sent, RTX
    /// retransmissions sent, NACK'd sequences requested, RTX packets recovered on receive, and keyframe (PLI)
    /// requests sent. The send-side counters are meaningful on a sender, the recover/request counters on a
    /// receiver. Logged as per-second deltas by the media layer to localise loss in the pipeline.
    /// </summary>
    public TransportLossStats CurrentLossStats => _rtp.LossStats;

    /// <summary>
    /// Gets the aggregated transport health (loss + RTT + rate). Meaningful on the sending side once feedback has
    /// arrived; a zeroed snapshot otherwise.
    /// </summary>
    public TransportHealthMetrics CurrentHealth
    {
        get
        {
            CapacityEstimate estimate = CurrentCapacity;
            return new TransportHealthMetrics(
                _rtp.Congestion?.LossRate ?? 0,
                estimate.SmoothedRoundTrip.Ticks / TimeSpan.TicksPerMicrosecond,
                estimate.MinimumRoundTrip.Ticks / TimeSpan.TicksPerMicrosecond,
                estimate.TargetBitsPerSecond,
                estimate.PacingBitsPerSecond
            );
        }
    }

    /// <summary>Gets how long the oldest video packet has waited to be sent.</summary>
    public TimeSpan VideoQueueDelay => _rtp.Pacer.VideoQueueDelay;

    /// <summary>
    /// Gets whether media flows: <see cref="CircuitBreakerState.Open"/> means transmission ceased after a
    /// persistent failure (RFC 8083), and <see cref="TrySendRtp"/> drops media until
    /// <see cref="TryResumeTransmission"/>.
    /// </summary>
    public CircuitBreakerState CircuitBreakerState => _rtp.Breakers.State;

    /// <summary>Gets where the path's ECN support stands: disabled until agreed, then tested, then used or failed.</summary>
    public EcnState EcnState => _rtp.Congestion?.EcnState ?? EcnState.Disabled;

    /// <summary>
    /// Gets the largest datagram the connection sends: what path MTU discovery has confirmed on the current
    /// path, or the base size while it has confirmed nothing larger or is not running.
    /// </summary>
    public int MaximumDatagramSize => _rtp.PathMtu.MaximumDatagramSize;

    /// <summary>
    /// Gets the largest RTP payload that fits <see cref="MaximumDatagramSize"/> with everything a packet and its
    /// repairs add. Packetizers read it per frame, so media follows the path MTU as it changes.
    /// </summary>
    public int MaximumRtpPayloadSize => _rtp.MaximumPayloadSize;

    /// <summary>Gets how long a repair takes to come over the path in use.</summary>
    internal TimeSpan RepairRoundTrip => _ice.RepairRoundTrip;

    /// <summary>Gets the wall clock now, as an NTP timestamp, on the clock sender reports use.</summary>
    internal ulong NtpNow => _clock.NtpNow;

    /// <summary>Gets what the last exchange agreed.</summary>
    internal SessionAgreement Agreement => _rtp.Agreement;

    /// <summary>Creates the offer, generates local credentials, and starts gathering ICE candidates.</summary>
    /// <returns>The offer to send.</returns>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public SdpDescription CreateOffer()
    {
        ThrowIfClosed();
        SdpDescription offer = _negotiator.Offer();
        if (_ice.Agent is null)
        {
            StartIce(IceRole.Controlling);
        }

        return offer;
    }

    /// <summary>Creates the answer to a previously set remote offer, and starts gathering ICE candidates.</summary>
    /// <returns>The answer to send.</returns>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public SdpDescription CreateAnswer()
    {
        ThrowIfClosed();
        SdpDescription offer = _remote
            ?? throw new InvalidOperationException("No remote offer set.");
        (SdpDescription answer, SessionAgreement agreement) = _negotiator.Answer(offer);
        _rtp.Apply(agreement);
        if (_ice.Agent is null)
        {
            // RFC 8445 section 6.1.1: with an ICE lite peer the full agent controls, whoever offered.
            StartIce(AnswererRole(offer));
        }

        return answer;
    }

    /// <summary>
    /// Waits until ICE has gathered every local candidate (bounded by <paramref name="limit"/>), for a
    /// description that carries them all to a peer that does not trickle.
    /// </summary>
    /// <param name="limit">The longest to wait.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when gathering finished or the limit passed.</returns>
    public Task WhenCandidatesGatheredAsync(
        TimeSpan limit,
        CancellationToken cancellationToken = default
    ) => _ice.Agent?.WhenGatheredAsync(limit, cancellationToken) ?? Task.CompletedTask;

    /// <summary>A local description with the candidates gathered so far in every section, ending them.</summary>
    /// <param name="description">The offer or answer.</param>
    /// <returns>The description with its candidates.</returns>
    public SdpDescription WithLocalCandidates(SdpDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        ImmutableArray<IceCandidate> candidates = _ice.LocalCandidates;

        // A section bundled into the tagged one carries no candidates (RFC 9429 sections 5.2.1 and 5.3.1): they are
        // the tagged section's, for the one transport.
        string tagged = description.TransportSection.Mid;
        return description with
        {
            Media =
            [
                .. description.Media.Select(m =>
                    description.BundleGroup is { } group
                    && group.Contains(m.Mid, StringComparer.Ordinal)
                    && m.Mid != tagged
                        ? m
                        : m with
                        {
                            Candidates = candidates,
                            EndOfCandidates = true,
                        }
                ),
            ],
        };
    }

    /// <summary>
    /// Begins an ICE restart (RFC 9429 section 5.2.3.1): fresh credentials and candidates, and a new offer to send. The
    /// DTLS-SRTP session is preserved, so media continues. The peer restarts in turn when it sees the changed
    /// credentials in this offer.
    /// </summary>
    /// <returns>The offer to send.</returns>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public SdpDescription RestartIce()
    {
        ThrowIfClosed();
        _restarting = true;
        _ice.Restart();
        return _negotiator.Offer();
    }

    /// <summary>
    /// Asks for a new DTLS association (RFC 8842 section 5.5): a re-offer with a new tls-id, setup actpass
    /// and an ICE restart, which gives the association its own 5-tuple (section 6). With a certificate, the
    /// new association authenticates with it, as after a certificate rotation. A peer that keeps the
    /// association it has answers with its tls-id unchanged, and nothing changes.
    /// </summary>
    /// <param name="certificate">The certificate for the new association; the current one when null.</param>
    /// <returns>The offer to send.</returns>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public SdpDescription RenewDtlsAssociation(RtcCertificate? certificate = null)
    {
        ThrowIfClosed();
        _dtls.Renew(certificate);
        return RestartIce();
    }

    /// <summary>Applies the peer's session description and, for an answer, fixes the DTLS role.</summary>
    /// <param name="description">The description.</param>
    /// <param name="type">Whether it is an offer or an answer.</param>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public void SetRemoteDescription(SdpDescription description, SdpType type)
    {
        ArgumentNullException.ThrowIfNull(description);
        ThrowIfClosed();

        // With BUNDLE the tagged section carries the transport (RFC 9143 section 7.1.3), whichever m= line it is.
        SdpMediaDescription transport = description.TransportSection;

        // RFC 4145 section 4.1: an answer is active or passive, never actpass.
        if (type == SdpType.Answer && transport.Setup == SdpSetup.ActPass)
        {
            throw new ArgumentException(
                "The answer's setup is actpass; an answer is active or passive.",
                nameof(description)
            );
        }

        bool restart = type == SdpType.Offer && AsksForRestart(transport);
        switch (_dtls.Apply(transport, type, restart))
        {
            case DtlsAssociationChange.Refused when type == SdpType.Offer:
                // Its sections are rejected in the answer (RFC 8842 section 5.3).
                _remote = description;
                return;
            case DtlsAssociationChange.Refused:
                _attempt.Settle("dtls_association_changed");
                SetState(PeerConnectionState.Failed);
                return;
            case DtlsAssociationChange.Replaced when _ice.Agent is { } running:
                // Records of the new association arrive on the restarted session's sockets from now; they wait for
                // its handshake.
                _secure.Replace(running, _dtls.Parameters());
                break;
        }

        // An offer before any answer replaces this side's own offer, as a WHEP counter-offer does (RFC 9429 section
        // 5.7, rollback): this side answers, so the peer controls ICE unless it is lite (RFC 8445 section 6.1.1).
        if (type == SdpType.Offer && _remote is null)
        {
            _ice.Agent?.SetRole(AnswererRole(description));
        }

        _remote = description;
        _rtp.Collisions.Avoid(description);
        if (restart)
        {
            _restarting = true;
            _ice.Restart();
        }

        if (type == SdpType.Answer)
        {
            _rtp.Apply(_negotiator.Accept(description));
        }

        _ice.SetRemote(transport);
        TakeCandidates(description);
    }

    /// <summary>
    /// Takes the peer's end-of-candidates indication (RFC 8838 section 14), from a trickle or a
    /// description; held until ICE starts. Candidates the peer sends later in this ICE session are ignored.
    /// </summary>
    public void EndRemoteIceCandidates() => _ice.EndRemoteCandidates();

    /// <summary>
    /// Trigger ICE mobility recovery: re-probe candidate pairs and fail over to whatever path now works,
    /// preserving the DTLS-SRTP session (keys + ROC). Called on a network change (or internally on consent
    /// loss). No-op before ICE starts.
    /// </summary>
    public void TriggerNetworkRecovery()
    {
        if (!Volatile.Read(ref _closing))
        {
            _ice.Agent?.TriggerRecovery();
        }
    }

    /// <summary>
    /// Adds a remote ICE candidate (trickle), buffering it if ICE has not started yet. One that arrives after
    /// the close is ignored: signaling delivers them late as a matter of course.
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    public void AddRemoteIceCandidate(IceCandidate candidate) => _ice.AddRemoteCandidate(candidate);

    /// <summary>
    /// Queues a media payload as an RTP packet at the connection's pacer, which protects and sends it in
    /// turn with the retransmissions and FEC repairs that share its budget. The sequence number is managed
    /// per SSRC; the <paramref name="extensions"/> the negotiation agreed on are written into its header.
    /// The payload is copied once, into the packet.
    /// </summary>
    /// <param name="payloadType">The RTP payload type.</param>
    /// <param name="ssrc">The stream's SSRC.</param>
    /// <param name="rtpTimestamp">The RTP timestamp.</param>
    /// <param name="marker">The marker bit.</param>
    /// <param name="payload">The payload.</param>
    /// <param name="extensions">
    /// The header extension values the packet carries, of those negotiated. A packet carrying video-timing
    /// gets its pacer exit stamped as it leaves, relative to its abs-capture-time.
    /// </param>
    /// <returns>False, dropping the packet, when DTLS-SRTP is not established yet.</returns>
    public bool TrySendRtp(
        byte payloadType,
        uint ssrc,
        uint rtpTimestamp,
        bool marker,
        ReadOnlySpan<byte> payload,
        RtpExtensionValues extensions = default
    ) => _rtp.TrySend(payloadType, ssrc, rtpTimestamp, marker, payload, extensions);

    /// <summary>
    /// Requests a keyframe from the peer for the given media SSRC, with a Picture Loss Indication (RFC 4585) or a Full
    /// Intra Request (RFC 5104), whichever was agreed. Called by a receiver whose decoder needs a fresh intra frame
    /// (e.g. on join or after loss).
    /// </summary>
    /// <param name="mediaSsrc">The peer's stream.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>False when no keyframe request was agreed or nothing could be sent yet.</returns>
    public async ValueTask<bool> RequestKeyframeAsync(
        uint mediaSsrc,
        CancellationToken cancellationToken = default
    ) => await _rtp.Keyframes.AskAsync(mediaSsrc, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Asks the peer to keep one of its streams under a bit rate (TMMBR), or to stop limiting it.
    /// </summary>
    /// <param name="mediaSsrc">The peer's stream.</param>
    /// <param name="bitsPerSecond">The limit; null takes it back.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>False when <c>ccm tmmbr</c> was not agreed or nothing could be sent yet.</returns>
    public async ValueTask<bool> RequestSendLimitAsync(
        uint mediaSsrc,
        long? bitsPerSecond,
        CancellationToken cancellationToken = default
    ) =>
        await _rtp
            .Limits.AskAsync(mediaSsrc, bitsPerSecond, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Stops asking for the packets of a stream up to a sequence number, because a complete frame ends there
    /// and nothing before it is of use any more (libwebrtc's <c>NackRequester::ClearUpTo</c>).
    /// </summary>
    /// <param name="ssrc">The received stream's SSRC.</param>
    /// <param name="sequenceNumber">The frame's last sequence number.</param>
    public void ForgetMissing(uint ssrc, ushort sequenceNumber) =>
        _rtp.Nacks.ForgetUpTo(ssrc, sequenceNumber);

    /// <summary>
    /// Drops the video that waits to be sent, with its repairs: for a keyframe that makes it obsolete.
    /// </summary>
    /// <returns>How many packets were dropped.</returns>
    public int DiscardQueuedVideo() => _rtp.DiscardVideo();

    /// <summary>
    /// Notes an encoded video frame as the media layer hands it over, so the congestion controller can keep
    /// the sender queue short and leave room for frames larger than nominal.
    /// </summary>
    /// <param name="bytes">The frame's size.</param>
    public void NoteMediaFrame(int bytes) =>
        _rtp.Congestion?.OnMediaFrame(bytes, _rtp.Pacer.QueueDelay);

    /// <summary>
    /// Resumes media after the circuit breaker opened, when the application has reason to think the problem
    /// passed (a user's decision, a new network path). Refused until as long as it took to trip has passed
    /// again (RFC 8083 section 4.5).
    /// </summary>
    /// <returns>Whether media flows again.</returns>
    public bool TryResumeTransmission() => _rtp.Breakers.TryResume();

    /// <summary>
    /// The bytes the connection has sent in a traffic class, with per-packet overhead; two samples give
    /// the class's rate.
    /// </summary>
    /// <param name="trafficClass">The class.</param>
    /// <returns>The bytes.</returns>
    public long SentBytes(TrafficClass trafficClass) => _rtp.Pacer.SentBytes(trafficClass);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        bool first;
        lock (_lifecycle)
        {
            first = !_closing;
            _closing = true;
        }

        if (!first)
        {
            await _closed.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            await CloseAsync().ConfigureAwait(false);
        }
        finally
        {
            _closed.SetResult();
        }
    }

    // RFC 8445 section 6.1.1: the offerer controls, unless it is ICE lite.
    private static IceRole AnswererRole(SdpDescription offer) =>
        offer.IceLite ? IceRole.Controlling : IceRole.Controlled;

    [LoggerMessage(
        EventId = 1100,
        Level = LogLevel.Information,
        Message = "PeerConnection established ({Protocol}, SRTP {Profile})"
    )]
    private static partial void LogConnected(
        ILogger logger,
        DtlsProtocols protocol,
        SrtpProtectionProfile? profile
    );

    [LoggerMessage(
        EventId = 1101,
        Level = LogLevel.Error,
        Message = "PeerConnection DTLS handshake failed"
    )]
    private static partial void LogHandshakeFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1116,
        Level = LogLevel.Information,
        Message = "Agreed: Cryptex {Cryptex}, encrypted extensions {EncryptedExtensions}, ECN {Ecn}, congestion feedback {Ccfb} (transport-wide {TransportWide}), reduced-size RTCP {ReducedSize}"
    )]
    private static partial void LogAgreed(
        ILogger logger,
        bool cryptex,
        bool encryptedExtensions,
        EcnCodepoint ecn,
        bool ccfb,
        bool transportWide,
        bool reducedSize
    );

    [LoggerMessage(
        EventId = 1175,
        Level = LogLevel.Warning,
        Message = "Consent to the path was lost and no other path is up; it takes an ICE restart to carry on"
    )]
    private static partial void LogConnectivityLost(ILogger logger);

    [LoggerMessage(
        EventId = 1178,
        Level = LogLevel.Information,
        Message = "Ignored remote {Candidate}: not a UDP address this stack can check (an mDNS name or TCP); a peer behind it is learned from its checks"
    )]
    private static partial void LogIgnoredCandidate(ILogger logger, string candidate);

    [LoggerMessage(
        EventId = 1216,
        Level = LogLevel.Warning,
        Message = "Closing after the peer did not go through"
    )]
    private static partial void LogCloseFailed(ILogger logger, Exception exception);

    // The parts' events, raised as this connection's.
    private void RelayEvents()
    {
        _ice.CandidateGathered += (_, candidate) => LocalIceCandidate?.Invoke(this, candidate);
        _secure.Renewed += (_, profile) => DtlsAssociationRenewed?.Invoke(this, profile);
        _secure.ClosedByPeer += (_, _) => _ = CloseAfterPeerAsync();
        _rtp.Receiver.Received += (_, packet) => RtpReceived?.Invoke(this, packet);
        _rtp.Keyframes.Requested += (_, ssrc) => KeyframeRequested?.Invoke(this, ssrc);
        _rtp.Collisions.Resolved += (_, change) => LocalSsrcChanged?.Invoke(this, change);
        _rtp.Reporter.SenderReportReceived += (_, report) =>
            SenderReportReceived?.Invoke(this, report);
        _rtp.Breakers.Changed += (_, change) => CircuitBreakerChanged?.Invoke(this, change);
        _rtp.PathMtu.Changed += (_, size) => MaximumDatagramSizeChanged?.Invoke(this, size);
        _rtp.CapacityChanged += (_, estimate) => CapacityChanged?.Invoke(this, estimate);
        _rtp.Ecn?.StateChanged += (_, state) => EcnStateChanged?.Invoke(this, state);
    }

    // An offer with other ICE credentials than the session's asks for a restart (RFC 8839 section 4.4.1.1.1).
    private bool AsksForRestart(SdpMediaDescription transport) =>
        _ice.Agent is not null
        && _remote?.TransportSection is { } before
        && (before.IceUfrag != transport.IceUfrag || before.IcePwd != transport.IcePwd);

    // The candidates a description carries, as a peer that does not trickle sends them.
    private void TakeCandidates(SdpDescription description)
    {
        foreach (
            string ignored in description
                .Media.SelectMany(static m => m.IgnoredCandidates)
                .Distinct(StringComparer.Ordinal)
        )
        {
            LogIgnoredCandidate(_logger, ignored);
        }

        foreach (
            IceCandidate candidate in description
                .Media.SelectMany(static m => m.Candidates)
                .Distinct()
        )
        {
            AddRemoteIceCandidate(candidate);
        }

        // RFC 8840 section 4.3 and RFC 8838 section 14: a transport section that ends with a=end-of-candidates carries
        // all the candidates there are.
        if (description.TransportSection.EndOfCandidates)
        {
            EndRemoteIceCandidates();
        }
    }

    private void StartIce(IceRole role)
    {
        _attempt.Start(role);
        SetState(PeerConnectionState.Connecting);
        _ice.Start(role, agent =>
        {
            _secure.Attach(agent);
            agent.DataReceived += OnDatagram;
            agent.StateChanged += OnIceStateChanged;
            agent.SelectedPathChanged += OnPathChanged;
        });
    }

    // RFC 7983 section 7: 20 to 63 is DTLS, 128 to 191 RTP or RTCP.
    private void OnDatagram(object? sender, IceDatagram datagram)
    {
        if (datagram.Data.IsEmpty)
        {
            return;
        }

        switch (datagram.Data.Span[0])
        {
            case >= 20 and <= 63:
                _secure.Deliver(datagram.Data.Span, datagram.PreviousSession);
                break;
            case >= 128 and <= 191:
                _rtp.Receive(datagram);
                break;
        }
    }

    private void OnPathChanged(object? sender, IcePath? path)
    {
        // Connected again once ICE is.
        if (path is null && State == PeerConnectionState.Connected)
        {
            SetState(PeerConnectionState.Disconnected);
        }

        _rtp.OnPathChanged(path);
    }

    private void OnIceStateChanged(object? sender, IceConnectionState state)
    {
        switch (state)
        {
            case IceConnectionState.Connected:
                _iceWasConnected = true;
                _restarting = false;
                if (Interlocked.Exchange(ref _handshakeStarted, 1) == 0)
                {
                    _ = ConnectAsync();
                }
                else if (State == PeerConnectionState.Disconnected)
                {
                    SetState(PeerConnectionState.Connected);
                }

                break;
            case IceConnectionState.Disconnected:
                if (State == PeerConnectionState.Connected)
                {
                    SetState(PeerConnectionState.Disconnected);
                }

                // An agent that cannot move by itself needs a restart to leave a path that went quiet. One without a
                // path asks when it has an address to restart from.
                if (!_restarting && _ice.Agent is { CanMovePath: false, SelectedPath: not null })
                {
                    OnConnectivityLost();
                }

                break;
            case IceConnectionState.Checking when _iceWasConnected && !_restarting:
                OnConnectivityLost();
                break;
            case IceConnectionState.Failed:
                _attempt.Settle("ice_failed");
                SetState(PeerConnectionState.Failed);
                break;
        }
    }

    private void OnConnectivityLost()
    {
        LogConnectivityLost(_logger);
        ConnectivityLost?.Invoke(this, EventArgs.Empty);
    }

    [SuppressMessage(
        "Design",
        "CA1031",
        Justification = "Whatever ended the handshake is logged and becomes the Failed state, which the application sees."
    )]
    private async Task ConnectAsync()
    {
        try
        {
            DtlsConnection? dtls = await _secure
                .ConnectAsync(_dtls.Parameters())
                .ConfigureAwait(false);
            if (dtls is null || !TryStartMedia())
            {
                return;
            }

            SessionAgreement agreed = _rtp.Agreement;
            LogConnected(_logger, dtls.NegotiatedProtocol, dtls.SrtpKeyingMaterial?.Profile);
            LogAgreed(
                _logger,
                agreed.SendsCryptex,
                !agreed.Extensions.Encrypted.IsEmpty,
                agreed.Ecn,
                agreed.CongestionControlFeedback,
                agreed.TransportWideFeedback,
                agreed.ReducedSizeRtcp
            );
            _attempt.Settle("connected");
            SetState(PeerConnectionState.Connected);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogHandshakeFailed(_logger, exception);
            _attempt.Settle("dtls_failed", exception);
            SetState(PeerConnectionState.Failed);
        }
    }

    // Starts the RTP session's timers, unless the connection was closed meanwhile.
    private bool TryStartMedia()
    {
        lock (_lifecycle)
        {
            if (_closing)
            {
                return false;
            }

            _rtp.Start();
            return true;
        }
    }

    private async Task CloseAfterPeerAsync()
    {
        try
        {
            await DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogCloseFailed(_logger, exception);
        }
    }

    // What close does in W3C's WebRTC ("close the connection"): the DTLS transport ends before ICE, so its
    // close_notify still reaches the peer.
    private async Task CloseAsync()
    {
        _ice.BeginClose();
        _secure.BeginClose();
        _metrics.ConnectionsActive.Add(-1);
        _attempt.Settle("closed");
        await _rtp.DisposeAsync().ConfigureAwait(false);
        SetState(PeerConnectionState.Closed);
        await _secure.DisposeAsync().ConfigureAwait(false);
        await _ice.DisposeAsync().ConfigureAwait(false);

        // After the agent: nothing arrives to open any more, and a send racing the close fails.
        _secure.ForgetKeys();
    }

    private void ThrowIfClosed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);

    private void SetState(PeerConnectionState state)
    {
        int previous;
        do
        {
            previous = Volatile.Read(ref _state);
            if (previous == (int)state || previous == (int)PeerConnectionState.Closed)
            {
                // Closed is final: what was still under way when it closed changes nothing.
                return;
            }
        } while (Interlocked.CompareExchange(ref _state, (int)state, previous) != previous);

        StateChanged?.Invoke(this, state);
    }
}
