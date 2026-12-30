using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Security;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Srtp;
using Agash.StreamTransport.WebRtc.Turn;
using Dtls.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.WebRtc;

/// <content>
/// A point-to-point WebRTC peer connection: it composes the ICE agent, the DTLS-SRTP transport, and the
/// SRTP/RTP layers behind a JSEP-style offer/answer surface. One BUNDLE transport carries all media
/// (rtcp-mux). Media is paced and sent with <see cref="TrySendRtp"/> and surfaced via <see cref="RtpReceived"/>.
/// </content>
public sealed partial class PeerConnection : IAsyncDisposable
{
    // UDP over IPv4 and the largest SRTP tag: what each packet costs the budget beyond itself.
    private static readonly int _packetOverhead = 28 + SrtpSession.MaxProtectionOverhead;

    // A compound's feedback entries, kept per thread: the ICE agent may receive on several sockets at
    // once, and a list for each compound would be allocated for every RTCP packet.
    [ThreadStatic]
    private static List<ushort>? _threadLost;

    [ThreadStatic]
    private static List<ushort>? _threadMissing;

    [ThreadStatic]
    private static List<(uint, byte)>? _threadFir;

    [ThreadStatic]
    private static List<TmmbEntry>? _threadTmmb;
    private readonly IMeterFactory? _meterFactory;
    private readonly WebRtcMetrics _metrics;
    private readonly PeerConnectionOptions _options;
    private readonly ILogger _logger;
    private readonly List<IceCandidate> _bufferedRemoteCandidates = [];
    private readonly List<IceCandidate> _localCandidates = [];
    private readonly Dictionary<uint, ushort> _sendSequence = [];
    private readonly Pacer _pacer;
    private readonly FrozenSet<uint> _audioSsrcs;
    private readonly ConcurrentDictionary<uint, RtpSendHistory> _sendHistory = new();
    private readonly Lock _gate = new();

    // RFC 3264 section 8: one o= session id for the connection, the version one higher per description.
    private readonly long _sessionId = SecureRandom.SessionId();

    private readonly ILoggerFactory _loggerFactory;
    private readonly TimeProvider _time;
    private readonly long _origin;

    // RFC 5104 section 4.3.1.2: a FIR for one of this endpoint's streams with a new command sequence number
    // from that requester asks for a decoder refresh point; a repeated number is a retransmission of a
    // request already served.
    private readonly Dictionary<(uint Requester, uint Target), byte> _firSequences = [];

    // The msid stream every sent track belongs to: hex, since an msid is an SDP token (RFC 8866), which
    // the base64 CNAME's '/' and '=' are not.
    private readonly string _streamId = Convert.ToHexStringLower(
        System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)
    );

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "Settling stops it, which the first of connecting, failing and closing does."
    )]
    private Activity? _connecting;
    private long _connectStarted;
    private int _connectSettled;

    // The certificate this side authenticates with; a renewal can bring another (RFC 8842 section 5.5).
    private RtcCertificate _certificate;
    private IceCredentials _localIceCredentials = IceCredentials.Generate();

    // The peer's end-of-candidates, held until ICE starts (RFC 8838 section 14).
    private bool _remoteCandidatesEnded;

    // Retransmission as negotiated: replaced whole when a description is applied, read without a lock.
    private RtxConfiguration _rtx = RtxConfiguration.None;
    private uint _rtcpSenderSsrc;

    [SuppressMessage("Usage", "CA2213", Justification = "CloseAsync disposes it.")]
    private IceAgent? _iceAgent;
    private IceDatagramTransport? _dtlsTransport;
    private DtlsConnection? _dtls;
    private int _dtlsStarted;

    // Taken first by whoever makes a DTLS association the connection's own, and by the close: an association that
    // completes after the close is let go of, and no timer starts any more.
    private readonly Lock _lifecycle = new();
    private bool _closing;

    // Completes once the first close is through; a later one waits for it.
    private readonly TaskCompletionSource _closed = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "CloseAsync takes it out of the field and disposes it."
    )]
    private SrtpSession? _srtp;
    private SdpDescription? _remoteDescription;
    private DtlsRole _dtlsRole = DtlsRole.Client;
    private long _sessionVersion;

    private ImmutableArray<DtlsFingerprint> _expectedRemoteFingerprints = [];
    private int _state = (int)PeerConnectionState.New;

    // This side's tls-id (RFC 8842 section 4): 144 random bits, in the attribute's alphabet. A new one
    // names each new association.
    private string _localTlsId = NewTlsId();

    // The DTLS association agreed; a description asking for another is taken with an ICE restart and
    // refused without one (RFC 8842 sections 3.1, 5.3 and 6).
    private DtlsAssociation? _association;
    private bool _refuseNewAssociation;

    // RFC 5104 section 4.3.1.1: the command sequence number, one higher per new request.
    private int _firSequence;

    // Whether ICE had connected, and whether a restart this side made or the peer asked for is under way,
    // so checking again reads as a lost path only when neither explains it.
    private volatile bool _iceWasConnected;
    private volatile bool _restarting;

    // IsOwnSource as a delegate, made once.
    private Func<uint, bool>? _isOwnSource;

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
        _options = options;
        _meterFactory = meterFactory;
        _metrics = WebRtcMetrics.For(meterFactory);
        _metrics.ConnectionsActive.Add(1);
        _time = timeProvider ?? TimeProvider.System;
        _origin = _time.GetTimestamp();
        ArgumentNullException.ThrowIfNull(certificate);
        _certificate = certificate;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<PeerConnection>();
        _controller = controller;

        // Path MTU discovery adapts what a sender sends, so it runs with the sender's controller.
        _pathMtuOptions = controller is not null ? options.PathMtu : null;
        _pathMtuOptions?.Validate();
        _datagramLimit = (options.PathMtu ?? new PathMtuOptions()).BaseSize;

        foreach (MediaLine line in options.Media)
        {
            if (_rtcpSenderSsrc == 0)
            {
                _rtcpSenderSsrc = line.LocalSsrc;
            }
        }

        _audioSsrcs = options
            .Media.Where(static l => l.Kind == SdpMediaKind.Audio)
            .Select(static l => l.LocalSsrc)
            .ToFrozenSet();
        _pacer = new Pacer(
            TransmitAsync,
            _packetOverhead,
            _time,
            _loggerFactory.CreateLogger<Pacer>()
        )
        {
            BitsPerSecond = Math.Max(0, controller?.Current.PacingBitsPerSecond ?? 0),
            Gate = controller is null ? null : MayTransmit,
        };

        _ecnValidator.StateChanged += OnEcnState;

        // A receive-only endpoint still reports, under an SSRC of its own.
        while (_rtcpSenderSsrc == 0)
        {
            _rtcpSenderSsrc = SecureRandom.Ssrc();
        }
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
    /// Raised when consent to the path media used was lost and no other path is up (RFC 7675). The
    /// credentials in use cannot reach the peer again, so it takes an ICE restart (<see cref="RestartIce"/>,
    /// offered to the peer) to carry on; without one the connection fails after
    /// <see cref="IceTimings.FailureTimeout"/>.
    /// </summary>
    public event EventHandler? ConnectivityLost;

    /// <summary>Gets the current connection state.</summary>
    public PeerConnectionState State => (PeerConnectionState)Volatile.Read(ref _state);

    /// <summary>
    /// Gets the negotiated media per section, available once offer/answer completes (after <see cref="CreateAnswer"/>
    /// on the answerer, or <see cref="SetRemoteDescription"/> with an answer on the offerer). The media layer
    /// reads the agreed codec + payload type + send SSRC from here.
    /// </summary>
    public ImmutableArray<NegotiatedMediaInfo> NegotiatedMedia { get; private set; } = [];

    /// <summary>Gets the local DTLS certificate fingerprint (advertised in offers/answers).</summary>
    public DtlsFingerprint LocalFingerprint => _certificate.Fingerprint;

    /// <summary>Gets the path media takes, once ICE has selected one; null before and during a recovery.</summary>
    public IcePath? SelectedPath => _iceAgent?.SelectedPath;

    /// <summary>Creates the offer, generates local credentials, and starts gathering ICE candidates.</summary>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public SdpDescription CreateOffer()
    {
        ThrowIfClosed();
        ImmutableArray<SdpMediaDescription>.Builder media =
            ImmutableArray.CreateBuilder<SdpMediaDescription>(_options.Media.Length);
        foreach (MediaLine line in _options.Media)
        {
            media.Add(
                BuildMediaSection(
                    line.Mid,
                    line.Kind,
                    line.Codecs,
                    line.LocalSsrc,
                    SdpSetup.ActPass,
                    line.Direction,
                    line.RtxSsrc,
                    line.FecSsrc
                ) with
                {
                    RtcpMuxOnly = true,
                }
            );
        }

        if (_iceAgent is null)
        {
            StartIce(IceRole.Controlling);
        }

        TagTlsId(media, _localTlsId);
        return Describe(
            media.DrainToImmutable(),
            ImmutableArray.CreateRange(_options.Media, static l => l.Mid)
        );
    }

    /// <summary>Creates the answer to a previously set remote offer, and starts gathering ICE candidates.</summary>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public SdpDescription CreateAnswer()
    {
        ThrowIfClosed();
        SdpDescription offer = _remoteDescription
            ?? throw new InvalidOperationException("No remote offer set.");

        // RFC 5763 section 5 and RFC 8842 section 5.3: the answer's role follows the offer's. JSEP offers
        // actpass and this side takes the client; an offer that is active or passive leaves the other.
        // Once an association stands, an actpass offer keeps the roles it has.
        SdpMediaDescription offered0 = offer.TransportSection;
        _dtlsRole = AnswerRole(offered0.Setup);
        SdpSetup answerSetup = _dtlsRole == DtlsRole.Client ? SdpSetup.Active : SdpSetup.Passive;
        _association ??= new DtlsAssociation(offered0.TlsId, [.. offered0.Fingerprints], _dtlsRole);

        ImmutableArray<SdpMediaDescription>.Builder media =
            ImmutableArray.CreateBuilder<SdpMediaDescription>(offer.Media.Length);
        ImmutableArray<NegotiatedMediaInfo>.Builder negotiated =
            ImmutableArray.CreateBuilder<NegotiatedMediaInfo>(offer.Media.Length);
        HashSet<SdpMediaKind> answeredKinds = [];
        bool bundled = offer.BundleGroup is { Length: > 0 };

        // One identifier names one extension across the whole BUNDLE group (RFC 9143 section 12), as it
        // does within a section (RFC 8285 section 6): one naming two is ambiguous on the shared transport,
        // so the answer leaves it out of every section, as it does a duplicate within one.
        // ! Read only when the offer bundles.
        RtpExtensionIdSet bundleConflicts = bundled
            ? RtpExtensionMap.Conflicting(
                offer
                    .Media.Where(m =>
                        !m.Rejected
                        && offer.BundleGroup!.Value.Contains(m.Mid, StringComparer.Ordinal)
                    )
                    .SelectMany(static m => m.Extensions)
            )
            : default;
        foreach (SdpMediaDescription remote in offer.Media)
        {
            uint ssrc = LocalSsrcFor(remote.Mid, remote.Kind);

            // Sections this endpoint does not run are rejected as offered (RFC 3264 section 6): one already
            // rejected; one that is not RTP (a data channel); one without rtcp-mux, which JSEP's require
            // policy refuses (RFC 9429 section 5.8, RFC 8834 section 4.5); a second of one kind, since
            // sections must not share an SSRC (RFC 9143 section 9.2); and, with no BUNDLE group offered,
            // every section after the first, as each would need a transport of its own.
            string? refusal;
            if (remote.Rejected)
            {
                refusal = "rejected in the offer";
            }
            else if (_refuseNewAssociation)
            {
                refusal =
                    "the offer asks for a new DTLS association, which this connection does not make";
            }
            else if (!remote.Protocol.Contains("RTP", StringComparison.Ordinal))
            {
                refusal = $"not RTP ({remote.Protocol})";
            }
            else if (!remote.RtcpMux)
            {
                refusal = "offered without rtcp-mux";
            }
            else if (answeredKinds.Contains(remote.Kind))
            {
                refusal = "a second section of its kind";
            }
            else if (!bundled && answeredKinds.Count > 0)
            {
                refusal = "not bundled, and only one transport runs";
            }
            else
            {
                refusal =
                    bundled
                    && !offer.BundleGroup!.Value.Contains(remote.Mid, StringComparer.Ordinal)
                        ? "outside the offered BUNDLE group, and only one transport runs"
                        : null;
            }

            if (refusal is not null)
            {
                LogSectionRefused(_logger, remote.Kind, remote.Mid, refusal);
                media.Add(Refuse(remote, answerSetup));
                continue;
            }

            // Answer with the offered codecs we also support (matched by encoding name + clock), keeping the
            // offerer's payload types and preference order and describing each with our own format
            // parameters and feedback (RFC 3264). If we support none, echo the offer.
            ImmutableArray<SdpCodec> local = LocalCodecsFor(remote.Kind);
            ImmutableArray<SdpCodec>.Builder offered = ImmutableArray.CreateBuilder<SdpCodec>();
            ImmutableArray<SdpCodec>.Builder answered = ImmutableArray.CreateBuilder<SdpCodec>();
            foreach (SdpCodec rc in remote.Codecs)
            {
                // RFC 5761 section 4: with RTCP multiplexed, 64 to 95 are not payload types.
                if (Rtx.IsRtx(rc) || rc.PayloadType is >= 64 and <= 95)
                {
                    continue;
                }

                foreach (SdpCodec lc in local)
                {
                    if (Rtx.IsRtx(lc))
                    {
                        continue;
                    }

                    // One payload type per codec: a browser offers several of each (H.264 profiles and
                    // packetization modes), and the first that matches is the one used.
                    if (
                        CodecsMatch(lc, rc)
                        && !answered.Any(a =>
                            string.Equals(
                                a.EncodingName,
                                lc.EncodingName,
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                    )
                    {
                        // RFC 4585 section 4.2: the answer adds no feedback the offer did not list.
                        offered.Add(rc);
                        answered.Add(
                            lc with
                            {
                                PayloadType = rc.PayloadType,
                                RtcpFeedback = AgreedFeedback(lc, rc),
                            }
                        );
                        break;
                    }
                }
            }

            // Retransmission for each answered codec the offer pairs with an rtx codec (RFC 4588), when this
            // endpoint retransmits on the line or takes the peer's retransmissions.
            uint? rtxSsrc = LocalRtxSsrcFor(remote.Mid, remote.Kind);
            if (rtxSsrc is not null || local.Any(Rtx.IsRtx))
            {
                // Only the codecs answered so far; the rtx codecs added here are not paired again.
                for (int i = 0, primaries = answered.Count; i < primaries; i++)
                {
                    SdpCodec primary = answered[i];
                    if (
                        remote.Codecs.FirstOrDefault(c => Rtx.Repairs(c) == primary.PayloadType) is
                        { EncodingName: not null } repair
                    )
                    {
                        offered.Add(repair);
                        answered.Add(Rtx.For(repair.PayloadType, primary.PayloadType));
                    }
                }
            }

            // A section with no codec in common is rejected (RFC 3264 section 6): port 0, listing the
            // offered formats, and no media negotiated for it.
            if (answered.Count == 0)
            {
                LogSectionRejected(_logger, remote.Kind, remote.Mid);
                media.Add(Refuse(remote, answerSetup));
                continue;
            }

            _ = answeredKinds.Add(remote.Kind);

            ImmutableArray<SdpCodec> answerCodecs = answered.DrainToImmutable();
            ImmutableArray<SdpCodec> remoteCodecs = offered.DrainToImmutable();
            bool repairs = answerCodecs.Any(Rtx.IsRtx);
            bool protects = answerCodecs.Any(FlexFec.IsFlexFec);

            media.Add(
                BuildMediaSection(
                    remote.Mid,
                    remote.Kind,
                    answerCodecs,
                    ssrc,
                    answerSetup,
                    Answer(remote.Direction, LocalDirectionFor(remote.Kind)),
                    repairs ? rtxSsrc : null,
                    protects ? LocalFecSsrcFor(remote.Mid, remote.Kind) : null
                ) with
                {
                    // An answer carries these only when the offer did (RFC 5506, RFC 8888 section 6).
                    RtcpReducedSize = remote.RtcpReducedSize,
                    CongestionControlFeedback = remote.CongestionControlFeedback,
                    TransportWideFeedback = AnswersTransportFeedback(remote),
                    Ecn = AnswerEcn(remote.Ecn),
                    Extensions = AnsweredExtensions(remote, bundleConflicts),
                    Protocol = remote.Protocol,
                    RtcpMux = true,
                    RtcpMuxOnly = false,
                }
            );
            negotiated.Add(
                new NegotiatedMediaInfo(remote.Kind, remote.Mid, ssrc, answerCodecs, remoteCodecs)
                {
                    SendLimitBitsPerSecond = remote.Bandwidth.MaximumRtpBitsPerSecond,
                    RemoteTrack = remote.Track,
                    RemoteCname = remote.Cname,
                }
            );
        }

        // RFC 8842 section 5.3: tls-id only when the offer carried one.
        if (offered0.TlsId is not null)
        {
            TagTlsId(media, _localTlsId);
        }

        ImmutableArray<SdpMediaDescription> sections = media.DrainToImmutable();
        AgreeExtensions(new SdpDescription { Media = sections });
        NegotiatedMedia = negotiated.DrainToImmutable();
        ApplyRemoteBandwidth(offer);
        NoteVoiceActivity(offer);
        NoteCryptex(offer);
        BuildSectionTables();
        ConfigureRtx(offer);
        ConfigureFec(offer);
        if (_iceAgent is null)
        {
            // RFC 8445 section 6.1.1: with an ICE lite peer the full agent controls, whoever offered.
            StartIce(offer.IceLite ? IceRole.Controlling : IceRole.Controlled);
        }

        // RFC 9143 section 7.3: a BUNDLE group only when the offer had one, of the sections accepted, the
        // answerer-tagged one first (section 7.3.1): the first of the offer's list accepted that is not
        // bundle-only in the offer, whose tag the answer's BUNDLE-tag then is.
        return Describe(sections, bundled ? AnswerGroup(offer, sections) : null);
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
    ) => _iceAgent?.WhenGatheredAsync(limit, cancellationToken) ?? Task.CompletedTask;

    /// <summary>A local description with the candidates gathered so far in every section, ending them.</summary>
    /// <param name="description">The offer or answer.</param>
    /// <returns>The description with its candidates.</returns>
    public SdpDescription WithLocalCandidates(SdpDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        ImmutableArray<IceCandidate> candidates;
        lock (_localCandidates)
        {
            candidates = [.. _localCandidates];
        }

        // A section bundled into the tagged one carries no candidates (RFC 9429 sections 5.2.1 and
        // 5.3.1): they are the tagged section's, for the one transport.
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
    /// Begin an ICE restart (RFC 8829): adopt fresh local ICE credentials, restart the agent (re-gather), and
    /// return a new offer to send. The DTLS-SRTP session is preserved, so media continues. The peer applies
    /// the new credentials and restarts in turn when it sees the changed ufrag in this offer.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public SdpDescription RestartIce()
    {
        ThrowIfClosed();
        _restarting = true;
        _localIceCredentials = IceCredentials.Generate();
        ForgetLocalCandidates();
        _iceAgent?.Restart(_localIceCredentials);

        // Build the offer from current media with the new credentials; the agent already exists (restarted),
        // so unlike CreateOffer this does not start a fresh ICE agent.
        ImmutableArray<SdpMediaDescription>.Builder media =
            ImmutableArray.CreateBuilder<SdpMediaDescription>(_options.Media.Length);
        foreach (MediaLine line in _options.Media)
        {
            media.Add(
                BuildMediaSection(
                    line.Mid,
                    line.Kind,
                    line.Codecs,
                    line.LocalSsrc,
                    SdpSetup.ActPass,
                    line.Direction,
                    line.RtxSsrc,
                    line.FecSsrc
                )
            );
        }

        TagTlsId(media, _localTlsId);
        return new SdpDescription { Media = media.DrainToImmutable() };
    }

    /// <summary>Applies the peer's session description and, for an answer, fixes the DTLS role.</summary>
    /// <exception cref="ObjectDisposedException">The connection is closed, by this side or by the peer.</exception>
    public void SetRemoteDescription(SdpDescription description, SdpType type)
    {
        ArgumentNullException.ThrowIfNull(description);
        ThrowIfClosed();
        // With BUNDLE the tagged section carries the transport (RFC 9143 section 7.1.3), whichever m= line
        // it is.
        SdpMediaDescription first = description.TransportSection;

        // An offer whose ICE ufrag differs from the established one is an ICE restart (RFC 8829): rotate our
        // own credentials and restart the agent so the answer carries fresh creds + re-gathered candidates.
        bool isRestartOffer =
            type == SdpType.Offer
            && _iceAgent is not null
            && _remoteDescription is { Media: [{ IceUfrag: { } prevUfrag }, ..] }
            && prevUfrag != first.IceUfrag;

        // RFC 4145 section 4.1: an answer is active or passive, never actpass.
        if (type == SdpType.Answer && first.Setup == SdpSetup.ActPass)
        {
            throw new ArgumentException(
                "The answer's setup is actpass; an answer is active or passive.",
                nameof(description)
            );
        }

        // RFC 8842 section 3.1: changed roles, a changed fingerprint set or a changed tls-id ask for a
        // new DTLS association. This connection keeps the one it has: an offer asking for another has
        // its sections rejected (section 5.3), and an answer asking for one ends the connection.
        DtlsRole role;
        if (type == SdpType.Answer)
        {
            role = first.Setup == SdpSetup.Active ? DtlsRole.Server : DtlsRole.Client;
        }
        else
        {
            role = AnswerRole(first.Setup);
        }

        if (
            _association is { } association
            && association.AskedToChange(first, role)
            && !AcceptNewAssociation(first, role, type, isRestartOffer)
        )
        {
            LogNewAssociationRefused(_logger, type);
            if (type == SdpType.Offer)
            {
                _refuseNewAssociation = true;
                _remoteDescription = description;
                return;
            }

            Settle("dtls_association_changed");
            SetState(PeerConnectionState.Failed);
            return;
        }

        // An offer before any answer replaces this side's own offer, as a WHEP counter-offer does (JSEP
        // section 5.7 rollback): this side answers, so the peer controls ICE unless it is lite (RFC 8445
        // section 6.1.1).
        if (type == SdpType.Offer && _remoteDescription is null && _iceAgent is { } offeredAgent)
        {
            offeredAgent.SetRole(description.IceLite ? IceRole.Controlling : IceRole.Controlled);
        }

        _refuseNewAssociation = false;
        _remoteDescription = description;
        AvoidSignalledCollisions(description);
        NoteRtcpCapabilities(description);
        _expectedRemoteFingerprints = first.Fingerprints;

        if (isRestartOffer)
        {
            _restarting = true;
            _localIceCredentials = IceCredentials.Generate();
            ForgetLocalCandidates();
            // ! A restart offer is one for a running agent.
            _iceAgent!.Restart(_localIceCredentials);
        }

        if (type == SdpType.Answer)
        {
            KeepAssociation();
            AgreeExtensions(description);

            // Offerer learns the role from the answerer's choice: their active => we are the DTLS server.
            _dtlsRole = role;
            _association ??= new DtlsAssociation(first.TlsId, [.. first.Fingerprints], role);

            // Record what the answerer accepted (in our payload-type space) as the negotiated media.
            ImmutableArray<NegotiatedMediaInfo>.Builder negotiated =
                ImmutableArray.CreateBuilder<NegotiatedMediaInfo>(description.Media.Length);
            foreach (SdpMediaDescription answered in description.Media)
            {
                if (answered.Rejected)
                {
                    LogSectionRejected(_logger, answered.Kind, answered.Mid);
                    continue;
                }

                ImmutableArray<SdpCodec> offered = LocalCodecsFor(answered.Kind);
                var ours = ImmutableArray.CreateRange(
                    answered.Codecs,
                    static (ac, offered) =>
                        offered.FirstOrDefault(oc => oc.PayloadType == ac.PayloadType)
                            is { EncodingName: not null } oc
                            ? oc
                            : ac,
                    offered
                );
                negotiated.Add(
                    new NegotiatedMediaInfo(
                        answered.Kind,
                        answered.Mid,
                        LocalSsrcFor(answered.Mid, answered.Kind),
                        ours,
                        answered.Codecs
                    )
                    {
                        SendLimitBitsPerSecond = answered.Bandwidth.MaximumRtpBitsPerSecond,
                        RemoteTrack = answered.Track,
                        RemoteCname = answered.Cname,
                    }
                );
            }

            NegotiatedMedia = negotiated.DrainToImmutable();
            ApplyRemoteBandwidth(description);
            NoteVoiceActivity(description);
            NoteCryptex(description);
            BuildSectionTables();
            ConfigureRtx(description);
            ConfigureFec(description);
        }

        _iceAgent?.SetRemoteCredentials(new IceCredentials(first.IceUfrag, first.IcePwd));
        _iceAgent?.SetRemoteOptions(first.IceOptions);

        foreach (
            string ignored in description
                .Media.SelectMany(static m => m.IgnoredCandidates)
                .Distinct(StringComparer.Ordinal)
        )
        {
            LogIgnoredCandidate(ignored);
        }

        // Candidates the description carries, as a peer that does not trickle sends them.
        foreach (
            IceCandidate candidate in description
                .Media.SelectMany(static m => m.Candidates)
                .Distinct()
        )
        {
            AddRemoteIceCandidate(candidate);
        }

        lock (_gate)
        {
            if (_iceAgent is { } agent)
            {
                foreach (IceCandidate candidate in _bufferedRemoteCandidates)
                {
                    agent.AddRemoteCandidate(candidate);
                }

                _bufferedRemoteCandidates.Clear();
            }
        }

        // RFC 8840 section 4.3 and RFC 8838 section 14: a description whose transport section ends with
        // a=end-of-candidates carries all the candidates there are.
        if (first.EndOfCandidates)
        {
            EndRemoteIceCandidates();
        }
    }

    /// <summary>
    /// Takes the peer's end-of-candidates indication (RFC 8838 section 14), from a trickle or a
    /// description; held until ICE starts. Candidates the peer sends later in this ICE session are ignored.
    /// </summary>
    public void EndRemoteIceCandidates()
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _closing))
            {
                return;
            }

            if (_iceAgent is { } agent)
            {
                agent.EndRemoteCandidates();
            }
            else
            {
                _remoteCandidatesEnded = true;
            }
        }
    }

    /// <summary>
    /// Trigger ICE mobility recovery: re-probe candidate pairs and fail over to whatever path now works,
    /// preserving the DTLS-SRTP session (keys + ROC). Called on a network change (or internally on consent
    /// loss). No-op before ICE starts.
    /// </summary>
    public void TriggerNetworkRecovery()
    {
        if (!Volatile.Read(ref _closing))
        {
            _iceAgent?.TriggerRecovery();
        }
    }

    /// <summary>
    /// Adds a remote ICE candidate (trickle), buffering it if ICE has not started yet. One that arrives after
    /// the close is ignored: signaling delivers them late as a matter of course.
    /// </summary>
    public void AddRemoteIceCandidate(IceCandidate candidate)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _closing))
            {
                return;
            }

            if (_iceAgent is { } agent)
            {
                agent.AddRemoteCandidate(candidate);
            }
            else
            {
                _bufferedRemoteCandidates.Add(candidate);
            }
        }
    }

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
    )
    {
        if (_srtp is null || TransmissionCeased)
        {
            return false;
        }

        ushort queueNumber = (ushort)Interlocked.Increment(ref _queueNumber);
        extensions = WithMid(ssrc, extensions);

        // RTP header + optional abs-capture-time + payload, with room to protect it in place and room
        // around it for a relay's framing. Rented from the shared pool so the per-packet path does not
        // allocate (matters on an SBC's GC).
        byte[] buffer = ArrayPool<byte>.Shared.Rent(
            IceAgent.SendHeadroom
                + IceAgent.SendTailroom
                + RtpPacket.FixedHeaderLength
                + Volatile.Read(ref _extensions).MaximumBlockLength
                + payload.Length
                + SrtpSession.MaxProtectionOverhead
        );
        int rtpLength = RtpPacket.WriteWithTimingOffset(
            buffer.AsSpan(IceAgent.SendHeadroom),
            marker,
            payloadType,
            queueNumber,
            rtpTimestamp,
            ssrc,
            payload,
            Volatile.Read(ref _extensions),
            extensions,
            out int timingAt
        );
        if (timingAt >= 0 && extensions.AbsoluteCaptureTimeNtp is { } timedCapture)
        {
            NotePacerStamp(ssrc, queueNumber, timingAt, timedCapture);
        }

        _pacer.Enqueue(
            new PacedPacket(
                buffer,
                rtpLength,
                _audioSsrcs.Contains(ssrc) ? TrafficClass.Audio : TrafficClass.Video
            )
            {
                Offset = IceAgent.SendHeadroom,
            }
        );

        return true;
    }

    /// <summary>
    /// Requests a keyframe from the peer by sending a Picture Loss Indication (RFC 4585) for the given
    /// media SSRC. Called by a receiver whose decoder needs a fresh intra frame (e.g. on join or after loss).
    /// </summary>
    /// <param name="mediaSsrc">The peer's stream.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>False when no keyframe request was agreed or nothing could be sent yet.</returns>
    public async ValueTask<bool> RequestKeyframeAsync(
        uint mediaSsrc,
        CancellationToken cancellationToken = default
    ) => await AskForKeyframeAsync(mediaSsrc, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The bytes the connection has sent in a traffic class, with per-packet overhead; two samples give
    /// the class's rate.
    /// </summary>
    /// <param name="trafficClass">The class.</param>
    /// <returns>The bytes.</returns>
    public long SentBytes(TrafficClass trafficClass) => _pacer.SentBytes(trafficClass);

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

    // The request without a task to await: a failed one is logged, and the next decode failure asks again.
    internal Task<bool> AskForKeyframeAsync(uint mediaSsrc, CancellationToken cancellationToken)
    {
        // RFC 4585 section 4.2: only feedback the description agreed is sent. PLI when agreed, else FIR
        // (RFC 5104 section 4.3.1), else nothing: the peer cannot be asked.
        bool pli = FeedbackAgreed(SdpMediaKind.Video, "nack pli");
        if (!pli && !FeedbackAgreed(SdpMediaKind.Video, "ccm fir"))
        {
            LogKeyframeRequestNotAgreed(_logger, mediaSsrc);
            return Task.FromResult(false);
        }

        OutgoingRtcp packet = BeginFeedback(20);
        uint sender = FeedbackSenderFor(mediaSsrc);
        packet.Advance(
            pli
                ? RtcpFeedback.BuildPli(packet.Free, sender, mediaSsrc)
                : RtcpFeedback.BuildFir(
                    packet.Free,
                    sender,
                    mediaSsrc,
                    (byte)Interlocked.Increment(ref _firSequence)
                )
        );
        Interlocked.Increment(ref _keyframeRequestsSent);
        return SendRtcpAsync(packet, pli ? "PLI" : "FIR", cancellationToken);
    }

    // RFC 8108 section 5.2: feedback about a stream goes out from the local SSRC of the media section
    // that receives it. A stream this side cannot place, or a section without a local SSRC, takes the
    // session's.
    internal uint FeedbackSenderFor(uint mediaSsrc)
    {
        if (
            SectionOf(mediaSsrc) is { } associated
            && _options.Media.FirstOrDefault(l => l.Mid == associated)?.LocalSsrc
                is uint local
                    and not 0
        )
        {
            return WireSsrc(local);
        }

        if (
            Volatile
                .Read(ref _remoteDescription)
                ?.Media.FirstOrDefault(m =>
                    m.Ssrc == mediaSsrc || m.RtxSsrc == mediaSsrc || m.FecSsrc == mediaSsrc
                )
                is { } section
            && LocalSsrcFor(section.Mid, section.Kind) is not 0 and var signalled
        )
        {
            return signalled;
        }

        foreach (UnsignalledRepair stream in Volatile.Read(ref _rtx).Unsignalled)
        {
            if (
                stream.MediaSsrc == mediaSsrc
                && _options.Media.FirstOrDefault(l => l.Mid == stream.Mid)?.LocalSsrc
                    is uint learned
                        and not 0
            )
            {
                return learned;
            }
        }

        return _rtcpSenderSsrc;
    }

    // RFC 8842 section 4: tls-id goes on the section carrying the transport, the first not rejected.
    private static void TagTlsId(ImmutableArray<SdpMediaDescription>.Builder media, string tlsId)
    {
        for (int i = 0; i < media.Count; i++)
        {
            if (!media[i].Rejected)
            {
                media[i] = media[i] with { TlsId = tlsId };
                return;
            }
        }
    }

    private static ImmutableArray<string> AnswerGroup(
        SdpDescription offer,
        ImmutableArray<SdpMediaDescription> answered
    )
    {
        // ! Read only when the offer bundles.
        ImmutableArray<string> accepted =
        [
            .. offer.BundleGroup!.Value.Where(mid =>
                answered.Any(m => m.Mid == mid && !m.Rejected)
            ),
        ];
        string? tagged = accepted.FirstOrDefault(mid =>
            offer.Media.Any(m => m.Mid == mid && !m.BundleOnly)
        );
        return tagged is null || accepted[0] == tagged
            ? accepted
            : [tagged, .. accepted.Where(mid => mid != tagged)];
    }

    // The feedback both sides list for a codec pair, the wildcard included (RFC 4585 section 4.2).
    private static ImmutableArray<string> AgreedFeedback(SdpCodec local, SdpCodec remote) =>
        [
            .. local.RtcpFeedback.Where(fb =>
                remote.RtcpFeedback.Contains(fb, StringComparer.OrdinalIgnoreCase)
            ),
        ];

    // RFC 4585 section 4.2: feedback both descriptions list for one of the section's codecs.
    private static bool FeedbackAgreed(NegotiatedMediaInfo section, string feedback)
    {
        for (int i = 0; i < section.Codecs.Length && i < section.RemoteCodecs.Length; i++)
        {
            if (
                section.Codecs[i].RtcpFeedback.Contains(feedback, StringComparer.OrdinalIgnoreCase)
                && section
                    .RemoteCodecs[i]
                    .RtcpFeedback.Contains(feedback, StringComparer.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }

    private static bool Sends(SdpDirection direction) =>
        direction is SdpDirection.SendRecv or SdpDirection.SendOnly;

    // The answer's direction: the offer's mirrored, then only what this endpoint does (RFC 3264 section 6.1).
    private static SdpDirection Answer(SdpDirection offered, SdpDirection local)
    {
        bool send = offered is SdpDirection.SendRecv or SdpDirection.RecvOnly;
        bool receive = offered is SdpDirection.SendRecv or SdpDirection.SendOnly;
        send &= local is SdpDirection.SendRecv or SdpDirection.SendOnly;
        receive &= local is SdpDirection.SendRecv or SdpDirection.RecvOnly;
        return (send, receive) switch
        {
            (true, true) => SdpDirection.SendRecv,
            (true, false) => SdpDirection.SendOnly,
            (false, true) => SdpDirection.RecvOnly,
            _ => SdpDirection.Inactive,
        };
    }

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
        EventId = 1100,
        Level = LogLevel.Information,
        Message = "PeerConnection established ({Protocol}, SRTP {Profile})"
    )]
    private static partial void LogConnected(
        ILogger logger,
        DtlsProtocols protocol,
        SrtpProtectionProfile profile
    );

    [LoggerMessage(
        EventId = 1101,
        Level = LogLevel.Error,
        Message = "PeerConnection DTLS handshake failed"
    )]
    private static partial void LogHandshakeFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1103,
        Level = LogLevel.Warning,
        Message = "The {Kind} section {Mid} is rejected: the peers share no codec for it."
    )]
    private static partial void LogSectionRejected(ILogger logger, SdpMediaKind kind, string mid);

    [LoggerMessage(
        EventId = 1188,
        Level = LogLevel.Warning,
        Message = "The remote {Type} asks for a new DTLS association (RFC 8842 section 3.1); this connection keeps its own and refuses it"
    )]
    private static partial void LogNewAssociationRefused(ILogger logger, SdpType type);

    [LoggerMessage(
        EventId = 1180,
        Level = LogLevel.Warning,
        Message = "The {Kind} section {Mid} is rejected: {Reason}"
    )]
    private static partial void LogSectionRefused(
        ILogger logger,
        SdpMediaKind kind,
        string mid,
        string reason
    );

    [LoggerMessage(
        EventId = 1181,
        Level = LogLevel.Information,
        Message = "No keyframe request sent for {Ssrc}: the description agreed neither PLI nor FIR"
    )]
    private static partial void LogKeyframeRequestNotAgreed(ILogger logger, uint ssrc);

    [LoggerMessage(
        EventId = 1182,
        Level = LogLevel.Debug,
        Message = "Dropped a {Bytes}-byte {Class} datagram above the path MTU of {Limit} bytes"
    )]
    private static partial void LogAbovePathMtu(
        ILogger logger,
        int bytes,
        TrafficClass @class,
        int limit
    );

    [LoggerMessage(
        EventId = 1175,
        Level = LogLevel.Warning,
        Message = "Consent to the path was lost and no other path is up; it takes an ICE restart to carry on"
    )]
    private static partial void LogConnectivityLost(ILogger logger);

    [LoggerMessage(
        EventId = 1176,
        Level = LogLevel.Warning,
        Message = "RTP sequence {Sequence} on SSRC {Ssrc} reached the wire out of order; it is dropped, as protecting it would reuse an SRTP index"
    )]
    private static partial void LogOutOfOrderDropped(ILogger logger, uint ssrc, ushort sequence);

    // The role this side answers with: the one an active or passive offer leaves, or for actpass the one
    // already agreed, the client's at first (RFC 8842 section 5.3).
    private DtlsRole AnswerRole(SdpSetup offered) =>
        offered switch
        {
            SdpSetup.Active => DtlsRole.Server,
            SdpSetup.Passive => DtlsRole.Client,
            _ => _association?.Role ?? DtlsRole.Client,
        };

    private SdpDescription Describe(
        ImmutableArray<SdpMediaDescription> media,
        ImmutableArray<string>? bundle
    ) =>
        new()
        {
            Media = media,
            SessionId = _sessionId,
            SessionVersion = Interlocked.Increment(ref _sessionVersion),
            BundleGroup = bundle is { Length: > 0 } ? bundle : null,
        };

    // A section refused as offered: port 0, its protocol and formats, nothing negotiated.
    private SdpMediaDescription Refuse(SdpMediaDescription remote, SdpSetup setup) =>
        BuildMediaSection(
            remote.Mid,
            remote.Kind,
            remote.Codecs,
            ssrc: 0,
            setup,
            SdpDirection.Inactive,
            rtxSsrc: null
        ) with
        {
            Rejected = true,
            Extensions = [],
            Protocol = remote.Protocol,
            Formats = remote.Formats,
            Codecs = remote.Protocol.Contains("RTP", StringComparison.Ordinal) ? remote.Codecs : [],
        };

    // Whether a negotiated section of the kind agreed the feedback for one of its codecs.
    private bool FeedbackAgreed(SdpMediaKind kind, string feedback)
    {
        foreach (NegotiatedMediaInfo section in NegotiatedMedia)
        {
            if (section.Kind == kind && FeedbackAgreed(section, feedback))
            {
                return true;
            }
        }

        return false;
    }

    // A restart gathers anew; the old candidates belong to the old credentials.
    private void ForgetLocalCandidates()
    {
        lock (_localCandidates)
        {
            _localCandidates.Clear();
        }
    }

    private ushort NextSequence(uint ssrc)
    {
        lock (_gate)
        {
            ushort sequence = _sendSequence.TryGetValue(ssrc, out ushort s)
                ? s
                : SecureRandom.SequenceNumber();
            _sendSequence[ssrc] = (ushort)(sequence + 1);
            return sequence;
        }
    }

    // The pacer's send: protect in place, account for it (congestion feedback, sender reports), send.
    // The pacer runs one send at a time in queue order, so SRTP protection is never concurrent.
    private ValueTask<bool> TransmitAsync(PacedPacket packet, CancellationToken cancellationToken)
    {
        if (
            _srtp is not { } srtp
            || _iceAgent is not { } agent
            || TransmissionCeased
            || !RtpPacket.TryParse(
                packet.Packet.Span,
                out RtpHeader header,
                out ReadOnlySpan<byte> payload
            )
        )
        {
            if (packet.Class == TrafficClass.Probe)
            {
                AbandonProbe();
            }

            return ValueTask.FromResult(false);
        }

        int payloadLength = payload.Length;
        Span<byte> wire = packet.Buffer.AsSpan(packet.Offset);
        uint setupSsrc = header.Ssrc;

        StampPacerExit(wire, setupSsrc, header.SequenceNumber);
        if (packet.Class == TrafficClass.Retransmission)
        {
            NoteRepeated(setupSsrc, payload);
        }

        // RFC 3550 section 5.1: the number increments by one for each packet sent, so it is given here. A
        // packet dropped in the queue leaves no gap that would look like loss, and retransmissions and probes,
        // which share the RTX stream and pass each other in the queue, stay in order (RFC 4588 section 4).
        ushort next = NextSequence(setupSsrc);
        BinaryPrimitives.WriteUInt16BigEndian(wire[2..], next);
        header = header with { SequenceNumber = next };

        // Kept for a NACK-driven retransmission, which takes a transport-wide number of its own.
        if (Volatile.Read(ref _rtx).Send.ContainsKey(setupSsrc))
        {
            _sendHistory
                .GetOrAdd(setupSsrc, static _ => new RtpSendHistory())
                .Store(header.SequenceNumber, packet.Packet.Span);
        }

        RewriteSsrc(wire);
        header = header with { Ssrc = WireSsrc(setupSsrc) };
        int length = StampTransportSequence(wire, packet.Length, out ushort? transportSequence);

        // RFC 8627 section 4.2.2: the parity covers everything after the fixed header, extensions included,
        // so it is taken from the packet as it leaves, with every stamp in it. The repair rides its own
        // SSRC behind the group it protects.
        if (
            Volatile.Read(ref _fec).Send is { } protecting
            && setupSsrc == protecting.ProtectedSsrc
            && AccumulateFec(wire[..length], protecting) is { } repair
        )
        {
            _pacer.Enqueue(repair);
        }

        if (!srtp.TryProtectRtp(wire, length, out int protectedLength))
        {
            LogOutOfOrderDropped(_logger, header.Ssrc, header.SequenceNumber);
            if (packet.Class == TrafficClass.Probe)
            {
                AbandonProbe();
            }

            return ValueTask.FromResult(false);
        }

        // RFC 8899 section 3, item 1: nothing but a probe goes out larger than the path MTU. After a black
        // hole falls back, media already packetized for the old size, and repairs of it, would only be lost.
        if (packet.Class != TrafficClass.Probe && protectedLength > MaximumDatagramSize)
        {
            LogAbovePathMtu(_logger, protectedLength, packet.Class, MaximumDatagramSize);
            return ValueTask.FromResult(false);
        }

        long now = NowMicros();
        if (
            _options.RepairOverStandby
            && packet.Class is TrafficClass.Retransmission or TrafficClass.Repair
            && agent.HasStandby
        )
        {
            return SendOnStandbyAsync(
                agent,
                packet,
                protectedLength,
                header,
                payloadLength,
                now,
                cancellationToken
            );
        }

        EcnCodepoint ecn = RecordSent(
            header.Ssrc,
            header.SequenceNumber,
            protectedLength,
            packet.Class,
            transportSequence
        );
        // Probes are meant to be lost (RFC 8899 section 3); they are not media a breaker watches.
        if (packet.Class != TrafficClass.Probe)
        {
            BreakerOnSent(header.Ssrc, protectedLength);
        }

        RecordSentForReports(header.Ssrc, header.PayloadType, header.Timestamp, payloadLength, now);
        if (packet.Class == TrafficClass.Retransmission)
        {
            Interlocked.Increment(ref _rtxPacketsSent);
            _metrics.Retransmissions.Add(1, WebRtcMetrics.Direction("sent"));
        }
        else if (packet.Class != TrafficClass.Probe)
        {
            Interlocked.Increment(ref _mediaPacketsSent);
            _metrics.PacketsSent.Add(1);
        }

        return SentAsync(
            agent.SendInPlaceAsync(
                packet.Buffer,
                packet.Offset,
                protectedLength,
                MarkingFor(packet.Class, ecn),
                cancellationToken
            )
        );
    }

    private static async ValueTask<bool> SentAsync(ValueTask send)
    {
        await send.ConfigureAwait(false);
        return true;
    }

    // A repair on the standby path: counted for reports and metrics, kept out of the media path's
    // congestion control and feedback, and sent on the media path after all if the standby went away.
    private async ValueTask<bool> SendOnStandbyAsync(
        Ice.IceAgent agent,
        PacedPacket packet,
        int protectedLength,
        RtpHeader header,
        int payloadLength,
        long now,
        CancellationToken cancellationToken
    )
    {
        RecordSentForReports(header.Ssrc, header.PayloadType, header.Timestamp, payloadLength, now);
        _metrics.StandbyRepairs.Add(1);
        if (packet.Class == TrafficClass.Retransmission)
        {
            Interlocked.Increment(ref _rtxPacketsSent);
        }

        if (
            !await agent
                .TrySendOnStandbyAsync(
                    packet.Buffer,
                    packet.Offset,
                    protectedLength,
                    MarkingFor(TrafficClass.Repair, EcnCodepoint.NotEct),
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            await agent
                .SendInPlaceAsync(
                    packet.Buffer,
                    packet.Offset,
                    protectedLength,
                    default,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        return true;
    }

    private void StartIce(IceRole role)
    {
        var agent = new IceAgent(
            _localIceCredentials,
            role,
            _options.IncludeLoopback,
            _loggerFactory.CreateLogger<IceAgent>(),
            socketFactory: _options.SocketFactory
                ?? new UdpIceSocketFactory(_options.LocalAddressPreferences),
            timings: _options.IceTimings,
            timeProvider: _time,
            transportPolicy: _options.IceTransportPolicy,
            meterFactory: _meterFactory
        );
        foreach (IPEndPoint stun in _options.StunServers)
        {
            agent.AddStunServer(stun);
        }

        foreach (TurnServer turn in _options.TurnServers)
        {
            agent.AddTurnServer(turn);
        }

        agent.LocalCandidateGathered += (_, c) =>
        {
            lock (_localCandidates)
            {
                _localCandidates.Add(c);
            }

            LocalIceCandidate?.Invoke(this, c);
        };
        _dtlsTransport = new IceDatagramTransport(agent);
        agent.DataReceived += OnTransportData;
        agent.RestartCompleted += OnRestartCompleted;
        agent.StateChanged += OnIceStateChanged;
        agent.SelectedPathChanged += OnPathChanged;

        if (_remoteDescription is { } remote)
        {
            SdpMediaDescription first = remote.TransportSection;
            agent.SetRemoteCredentials(new IceCredentials(first.IceUfrag, first.IcePwd));
            agent.SetRemoteOptions(first.IceOptions);
        }

        lock (_lifecycle)
        {
            if (_closing)
            {
                _ = agent.DisposeAsync().AsTask();
                ThrowIfClosed();
            }

            lock (_gate)
            {
                _iceAgent = agent;
                agent.Start();
                foreach (IceCandidate candidate in _bufferedRemoteCandidates)
                {
                    agent.AddRemoteCandidate(candidate);
                }

                _bufferedRemoteCandidates.Clear();
                if (_remoteCandidatesEnded)
                {
                    agent.EndRemoteCandidates();
                    _remoteCandidatesEnded = false;
                }
            }
        }

        // From starting ICE to the secure transport being up is one span and one measurement.
        _connectStarted = _time.GetTimestamp();
        _connecting = WebRtcDiagnostics.ActivitySource.StartActivity(
            "streamtransport.webrtc.connect"
        );
        _connecting?.SetTag(
            "streamtransport.webrtc.ice.role",
            role == IceRole.Controlling ? "controlling" : "controlled"
        );
        SetState(PeerConnectionState.Connecting);
    }

    // Records how connecting ended and closes its span, once.
    private void Settle(string outcome, Exception? failure = null)
    {
        if (Interlocked.Exchange(ref _connectSettled, 1) != 0 || _connectStarted == 0)
        {
            return;
        }

        IcePath? path = _iceAgent?.SelectedPath;
        _metrics.ConnectDuration.Record(
            _time.GetElapsedTime(_connectStarted).TotalSeconds,
            WebRtcMetrics.Outcome(outcome)
        );
        if (_connecting is { } activity)
        {
            activity.SetTag("streamtransport.outcome", outcome);
            if (path is { } selected)
            {
                activity.SetTag(
                    "streamtransport.webrtc.ice.local_kind",
                    WebRtcMetrics.Name(selected.LocalKind)
                );
                activity.SetTag(
                    "streamtransport.webrtc.ice.remote_kind",
                    WebRtcMetrics.Name(selected.RemoteKind)
                );
                activity.SetTag(
                    "network.type",
                    selected.Remote.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                        ? "ipv6"
                        : "ipv4"
                );
            }

            if (failure is not null)
            {
                activity.AddException(failure);
                activity.SetStatus(ActivityStatusCode.Error, failure.Message);
            }

            activity.Stop();
        }
    }

    private void OnIceStateChanged(object? sender, IceConnectionState iceState)
    {
        switch (iceState)
        {
            case IceConnectionState.Connected:
                _iceWasConnected = true;
                _restarting = false;
                if (Interlocked.Exchange(ref _dtlsStarted, 1) == 0)
                {
                    _ = RunDtlsHandshakeAsync();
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

                // An agent that cannot move by itself needs a restart to leave a path that went quiet.
                if (!_restarting && _iceAgent is { CanMovePath: false })
                {
                    LogConnectivityLost(_logger);
                    ConnectivityLost?.Invoke(this, EventArgs.Empty);
                }

                break;
            case IceConnectionState.Checking when _iceWasConnected && !_restarting:
                LogConnectivityLost(_logger);
                ConnectivityLost?.Invoke(this, EventArgs.Empty);
                break;
            case IceConnectionState.Failed:
                Settle("ice_failed");
                SetState(PeerConnectionState.Failed);
                break;
        }
    }

    // What close does in W3C's WebRTC ("close the connection"): the DTLS transport ends before ICE, so its
    // close_notify still reaches the peer.
    private async Task CloseAsync()
    {
        _metrics.ConnectionsActive.Add(-1);
        Settle("closed");
        DisposeCongestion();
        await _pacer.DisposeAsync().ConfigureAwait(false);
        await StopReportsAsync().ConfigureAwait(false);
        SetState(PeerConnectionState.Closed);
        if (_dtls is { } dtls)
        {
            await dtls.DisposeAsync().ConfigureAwait(false);
        }

        _dtlsTransport?.Complete();
        Volatile.Read(ref _pendingAssociation)?.Transport.Complete();
        _replacedTransport?.Complete();

        if (_iceAgent is { } agent)
        {
            await agent.DisposeAsync().ConfigureAwait(false);
        }

        // After the agent: nothing arrives to unprotect any more, and a send racing the close fails.
        Interlocked.Exchange(ref _srtp, value: null)?.Dispose();
        ForgetPreviousKeys();
    }

    private void ThrowIfClosed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);

    private async Task RunDtlsHandshakeAsync()
    {
        try
        {
            // ! Made with the agent, which connected before the handshake starts.
            (DtlsConnection dtls, SrtpKeyingMaterial keying) = await HandshakeAsync(
                    _dtlsTransport!,
                    _dtlsRole,
                    _certificate
                )
                .ConfigureAwait(false);
            if (!TryAdopt(dtls, keying))
            {
                await dtls.DisposeAsync().ConfigureAwait(false);
                return;
            }

            LogConnected(_logger, dtls.NegotiatedProtocol, keying.Profile);
            LogAgreed(
                _logger,
                _sendCryptex,
                !Volatile.Read(ref _extensions).Encrypted.IsEmpty,
                _ecnAgreed,
                _ccfbNegotiated,
                _transportFeedbackNegotiated,
                _rtcpReducedSize
            );
            Settle("connected");
            SetState(PeerConnectionState.Connected);
        }
        catch (Exception) when (Volatile.Read(ref _closing))
        {
            // Deliberately not logged: the close took the handshake's transport away.
        }
        catch (Exception ex)
        {
            LogHandshakeFailed(_logger, ex);
            Settle("dtls_failed", ex);
            SetState(PeerConnectionState.Failed);
        }
    }

    // The remote certificate is authenticated during the handshake by the fingerprint the peer signalled; a
    // description without one never reaches here, SdpReader rejects it.
    private async Task<(DtlsConnection Dtls, SrtpKeyingMaterial Keying)> HandshakeAsync(
        IceDatagramTransport transport,
        DtlsRole role,
        RtcCertificate certificate
    )
    {
        RemoteCertificateValidationCallback validate = DtlsFingerprint.CreateValidationCallback(
            _expectedRemoteFingerprints
        );
        DtlsConnection dtls =
            role == DtlsRole.Client
                ? await DtlsConnection
                    .ConnectAsync(transport, ClientOptions(validate, certificate))
                    .ConfigureAwait(false)
                : await DtlsConnection
                    .AcceptAsync(transport, ServerOptions(validate, certificate))
                    .ConfigureAwait(false);
        if (dtls.SrtpKeyingMaterial is { } keying)
        {
            return (dtls, keying);
        }

        await dtls.DisposeAsync().ConfigureAwait(false);
        throw new DtlsException("The peer negotiated no SRTP protection profile.");
    }

    // Makes the first association the connection's, unless it was closed meanwhile.
    private bool TryAdopt(DtlsConnection dtls, SrtpKeyingMaterial keying)
    {
        lock (_lifecycle)
        {
            if (_closing)
            {
                return false;
            }

            _dtls = dtls;
            _srtp = Keys(keying, _dtlsRole);
            StartCongestionTimers();
        }

        _ = FollowPeerCloseAsync(dtls);
        return true;
    }

    private SrtpSession Keys(SrtpKeyingMaterial keying, DtlsRole role) =>
        new(keying, role == DtlsRole.Client)
        {
            SendCryptex = _sendCryptex,
            EncryptedExtensions = Volatile.Read(ref _extensions).Encrypted,
        };

    private DtlsClientConnectionOptions ClientOptions(
        RemoteCertificateValidationCallback validate,
        RtcCertificate certificate
    ) =>
        new()
        {
            SrtpProtectionProfiles = [.. SrtpSession.Profiles],
            // ICE consent validates every path (RFC 7675), so DTLS needs no return routability check. No
            // connection ID either: records travel the ICE agent's selected pair, which ICE moves on its own,
            // so the association is never keyed to an address (RFC 9146 section 1's problem).
            PeerAddressValidation = DtlsPeerAddressValidation.Application,
            LoggerFactory = _loggerFactory,
            TimeProvider = _time,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ClientCertificates = [certificate.Certificate],
                RemoteCertificateValidationCallback = validate,
            },
        };

    // No cookie exchange: ICE connectivity checks have already proven the peer owns its address.
    private DtlsServerConnectionOptions ServerOptions(
        RemoteCertificateValidationCallback validate,
        RtcCertificate certificate
    ) =>
        new()
        {
            SrtpProtectionProfiles = [.. SrtpSession.Profiles],
            // ICE consent validates every path (RFC 7675), so DTLS needs no return routability check. No
            // connection ID either: records travel the ICE agent's selected pair, which ICE moves on its own,
            // so the association is never keyed to an address (RFC 9146 section 1's problem).
            PeerAddressValidation = DtlsPeerAddressValidation.Application,
            LoggerFactory = _loggerFactory,
            TimeProvider = _time,
            CookieExchange = false,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate.Certificate,
                ClientCertificateRequired = true,
                RemoteCertificateValidationCallback = validate,
            },
        };

    private void OnTransportData(object? sender, IceDatagram datagram)
    {
        Memory<byte> data = datagram.Data;
        byte ecn = datagram.Ecn;
        Span<byte> span = data.Span;
        if (span.IsEmpty)
        {
            return;
        }

        byte first = span[0];
        if (first is >= 20 and <= 63)
        {
            DtlsTransportFor(datagram.PreviousSession)?.Deliver(span);
            return;
        }

        if (first is >= 128 and <= 191)
        {
            int pt = span[1] & 0x7F;
            if (pt is >= 64 and <= 95)
            {
                ReceiveRtcp(data);
            }
            else
            {
                ReceiveRtp(data, ecn);
            }
        }
    }

    private void ReceiveRtcp(Memory<byte> data)
    {
        if (_srtp is not { } srtp)
        {
            return;
        }

        // Decrypt in place into the owned buffer - no copy.
        Span<byte> span = data.Span;
        if (!Unprotect(srtp, span, rtcp: true, out int length))
        {
            return;
        }

        ReadOnlySpan<byte> rtcp = span[..length];
        if (RtcpTimeoutFeedback.Resets(rtcp, _isOwnSource ??= IsOwnSource))
        {
            BreakerOnFeedback();
        }

        // Every feedback element of the compound, which may carry several for different SSRCs (RFC 8108).
        List<ushort> lost = _threadLost ??= [];
        List<(uint, byte)> fir = _threadFir ??= [];
        List<TmmbEntry> tmmb = _threadTmmb ??= [];
        lost.Clear();
        fir.Clear();
        tmmb.Clear();
        foreach (RtcpElement element in RtcpCompound.Enumerate(rtcp))
        {
            if (RtcpFeedback.TryReadPli(element, out uint pliSsrc))
            {
                KeyframeRequested?.Invoke(this, pliSsrc);
            }
            else if (RtcpFeedback.TryReadNack(element, out uint nackSsrc, lost))
            {
                if (lost.Count > 0)
                {
                    Retransmit(nackSsrc, lost);
                }

                lost.Clear();
            }
            else if (RtcpFeedback.TryReadFir(element, out uint requester, fir))
            {
                OnFullIntraRequests(requester, fir);
                fir.Clear();
            }
            else if (RtcpFeedback.TryReadTmmbr(element, out uint limiter, tmmb))
            {
                OnTmmbr(limiter, tmmb);
                tmmb.Clear();
            }
        }

        // RFC 8888 congestion-control feedback (PT 205, FMT 11) - drives the send-side controller, if any.
        OnCongestionFeedback(rtcp);

        // Sender and receiver reports: the round trip, the peer's sender-report timing and the members.
        OnReports(rtcp, data.Length);
    }

    private void OnFullIntraRequests(
        uint requester,
        List<(uint TargetSsrc, byte Sequence)> requests
    )
    {
        foreach ((uint target, byte sequence) in requests)
        {
            if (!IsOwnSource(target))
            {
                continue;
            }

            lock (_firSequences)
            {
                if (
                    _firSequences.TryGetValue((requester, target), out byte last)
                    && last == sequence
                )
                {
                    continue;
                }

                _firSequences[(requester, target)] = sequence;
            }

            KeyframeRequested?.Invoke(this, target);
        }
    }

    // Repairs go through the pacer ahead of new video and inside the same budget (RFC 4588 section 7).
    private void Retransmit(uint wireSsrc, List<ushort> lostSequences)
    {
        // Feedback names the SSRC as it went out; the history keeps the one the stream set up with.
        uint mediaSsrc = SetupSsrc(wireSsrc);
        if (
            !_retransmit
            || !Volatile.Read(ref _rtx).Send.TryGetValue(mediaSsrc, out RtxSender? rtx)
            || !_sendHistory.TryGetValue(mediaSsrc, out RtpSendHistory? history)
        )
        {
            return;
        }

        TimeSpan spacing = RepairRoundTrip / 2;
        Span<byte> held = stackalloc byte[RtpSendHistory.MaximumPacketLength];
        foreach (ushort seq in lostSequences)
        {
            // The repair travels with the rtx payload type paired with the original's (RFC 4588).
            if (
                !history.TryTakeForRepeat(seq, Now, spacing, held, out int heldLength)
                || heldLength < 2
                || !rtx.PayloadTypes.TryGetValue((byte)(held[1] & 0x7F), out byte rtxPayloadType)
            )
            {
                continue;
            }

            ReadOnlySpan<byte> original = held[..heldLength];
            byte[] buffer = ArrayPool<byte>.Shared.Rent(
                IceAgent.SendHeadroom
                    + IceAgent.SendTailroom
                    + original.Length
                    + 2
                    + TransportSequenceRoom
                    + SrtpSession.MaxProtectionOverhead
            );
            if (
                RtxStream.TryWrap(
                    original,
                    buffer.AsSpan(IceAgent.SendHeadroom),
                    rtxPayloadType,
                    rtx.Ssrc,
                    rtxSequence: 0, // given as it leaves
                    out int rtxLength
                )
            )
            {
                _pacer.Enqueue(
                    new PacedPacket(buffer, rtxLength, TrafficClass.Retransmission)
                    {
                        Offset = IceAgent.SendHeadroom,
                    }
                );
            }
            else
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private void ReceiveRtp(Memory<byte> data, byte ecn)
    {
        if (_srtp is not { } srtp)
        {
            return;
        }

        // Decrypt in place into the borrowed buffer - no copy.
        Span<byte> span = data.Span;
        if (
            !Unprotect(srtp, span, rtcp: false, out int plaintextLength)
            || !RtpPacket.TryParse(
                span[..plaintextLength],
                Volatile.Read(ref _extensions),
                out RtpHeader header,
                out ReadOnlySpan<byte> payload
            )
        )
        {
            return;
        }

        // RFC 3550 section 8.2: the peer sending from one of this side's SSRCs.
        CheckCollision(header.Ssrc);

        // Congestion feedback and reception reports cover what crossed the wire, so a retransmission
        // counts under the RTX stream's SSRC and sequence.
        long arrivalMicros = NowMicros();
        RecordArrival(
            header.Ssrc,
            header.SequenceNumber,
            header.Extensions.TransportSequence,
            arrivalMicros,
            ecn,
            header.Marker
        );
        RecordReceivedForReports(header, plaintextLength, arrivalMicros);
        _ = LearnUnsignalled(header.Ssrc, header.PayloadType);

        // RTX retransmission (RFC 4588): unwrap to the original packet and deliver that, so a NACK-recovered
        // packet reaches the depacketizer (and the loss tracker) as if it had never been lost. Done into a
        // rented buffer because the recovered packet is larger than the borrowed receive slice can describe.
        if (
            TryRecognizeRtx(
                header.Ssrc,
                header.PayloadType,
                out uint mediaSsrc,
                out byte originalPayloadType
            )
        )
        {
            byte[] recovered = ArrayPool<byte>.Shared.Rent(plaintextLength);
            try
            {
                if (
                    RtxStream.TryUnwrap(
                        span[..plaintextLength],
                        recovered,
                        originalPayloadType,
                        mediaSsrc,
                        out int recoveredLength
                    )
                    && RtpPacket.TryParse(
                        recovered.AsSpan(0, recoveredLength),
                        Volatile.Read(ref _extensions),
                        out RtpHeader rtxHeader,
                        out ReadOnlySpan<byte> rtxPayload
                    )
                )
                {
                    Interlocked.Increment(ref _rtxPacketsRecovered);
                    _metrics.Retransmissions.Add(1, WebRtcMetrics.Direction("recovered"));
                    DeliverMedia(
                        rtxHeader,
                        recovered.AsMemory(0, recoveredLength),
                        recoveredLength,
                        rtxPayload,
                        asSent: false
                    );
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(recovered);
            }

            return;
        }

        DeliverMedia(header, data, plaintextLength, payload, asSent: true);
    }

    // Common delivery for an original or RTX-recovered media packet: record its arrival for congestion feedback
    // and loss recovery, run FlexFEC, then hand the payload up as a zero-copy slice of its backing buffer.
    private void DeliverMedia(
        RtpHeader header,
        Memory<byte> packet,
        int plaintextLength,
        ReadOnlySpan<byte> payload,
        bool asSent
    )
    {
        // Loss recovery (NACK): only for media the peer said it retransmits.
        if (Volatile.Read(ref _rtx).Repairable.Contains(header.Ssrc))
        {
            OnMediaSequence(header.Ssrc, header.SequenceNumber);
        }

        // FlexFEC: a repair packet recovers a lost media packet; a protected media packet is cached for recovery.
        // One rebuilt from a retransmission is not: its header extensions differ from those of the packet the
        // parity was taken from, and every packet recovered with it would come out wrong.
        if (Volatile.Read(ref _fec).Receive is { } fecFrom)
        {
            if (header.Ssrc == fecFrom.FecSsrc)
            {
                OnFecPacket(packet.Span[..plaintextLength], payload, fecFrom.ProtectedSsrc);
                return;
            }

            if (asSent && header.Ssrc == fecFrom.ProtectedSsrc)
            {
                CacheProtectedPacket(packet.Span[..plaintextLength]);
            }
        }

        // RFC 9143 section 9.2: a stream that fits no section is not decoded.
        if (AssociateSection(header) is not { } section)
        {
            return;
        }

        int payloadOffset = plaintextLength - payload.Length;
        RtpReceived?.Invoke(
            this,
            new ReceivedRtpPacket(
                header with
                {
                    Mid = section,
                },
                packet.Slice(payloadOffset, payload.Length)
            )
        );
    }

    private SdpMediaDescription BuildMediaSection(
        string mid,
        SdpMediaKind kind,
        ImmutableArray<SdpCodec> codecs,
        uint ssrc,
        SdpSetup setup,
        SdpDirection direction,
        uint? rtxSsrc,
        uint? fecSsrc = null
    ) =>
        new()
        {
            Kind = kind,
            Mid = mid,
            Direction = direction,
            Codecs = codecs,
            IceUfrag = _localIceCredentials.UsernameFragment,
            IceOptions = IceOptions.Supported,
            IcePwd = _localIceCredentials.Password,
            Fingerprints = [_certificate.Fingerprint],
            Setup = setup,
            Ssrc = ssrc == 0 ? null : WireSsrc(ssrc),
            PreviousSsrcs = ssrc == 0 ? [] : PreviousSsrcs(ssrc),
            RtxSsrc = ssrc == 0 || rtxSsrc is not { } rtx ? null : WireSsrc(rtx),
            FecSsrc =
                ssrc == 0
                || direction is SdpDirection.RecvOnly or SdpDirection.Inactive
                || fecSsrc is not { } fec
                    ? null
                    : WireSsrc(fec),
            Cname = _cname,
            Ecn = LocalEcnCapability,
            Extensions = OfferedExtensions(kind),
            Bandwidth = ReceiveBandwidth(mid, kind, direction),
            Cryptex = _options.Cryptex,
            MediaStreamId = Sends(direction) ? _streamId : null,
            TrackId = Sends(direction) ? $"{_streamId}-{mid}" : null,
        };

    private uint LocalSsrcFor(string mid, SdpMediaKind kind) =>
        (
            _options.Media.FirstOrDefault(l => l.Kind == kind && l.Mid == mid)
            ?? _options.Media.FirstOrDefault(l => l.Kind == kind)
        )?.LocalSsrc
        ?? 0;

    private uint? LocalFecSsrcFor(string mid, SdpMediaKind kind) =>
        (
            _options.Media.FirstOrDefault(l => l.Kind == kind && l.Mid == mid)
            ?? _options.Media.FirstOrDefault(l => l.Kind == kind)
        )?.FecSsrc;

    private uint? LocalRtxSsrcFor(string mid, SdpMediaKind kind) =>
        (
            _options.Media.FirstOrDefault(l => l.Kind == kind && l.Mid == mid)
            ?? _options.Media.FirstOrDefault(l => l.Kind == kind)
        )?.RtxSsrc;

    // What retransmission the negotiation agreed: per line, an rtx codec on both sides for a media
    // codec. This endpoint sends repairs of its media on its RTX SSRC with the rtx payload type paired
    // with the original's; it asks for repairs (NACK) of the peer's media the peer announced an RTX SSRC
    // for where both sides agreed nack (RFC 4585 section 4.2), and reads repairs back by that SSRC.
    private void ConfigureRtx(SdpDescription remote)
    {
        Dictionary<uint, RtxSender> send = [];
        Dictionary<uint, RtxReceiver> receive = [];
        HashSet<uint> repairable = [];
        List<UnsignalledRepair> unsignalled = [];
        foreach (NegotiatedMediaInfo media in NegotiatedMedia)
        {
            Dictionary<byte, byte> rtxFor = [];
            foreach (SdpCodec codec in media.Codecs)
            {
                if (Rtx.Repairs(codec) is { } primary)
                {
                    rtxFor[(byte)primary] = (byte)codec.PayloadType;
                }
            }

            if (rtxFor.Count == 0)
            {
                continue;
            }

            if (LocalRtxSsrcFor(media.Mid, media.Kind) is { } localRtx && media.LocalSsrc != 0)
            {
                send[media.LocalSsrc] = new RtxSender(localRtx, rtxFor.ToFrozenDictionary());
            }

            bool nack = FeedbackAgreed(media, "nack");
            SdpMediaDescription? section = remote.Media.FirstOrDefault(m => m.Mid == media.Mid);
            if (section is { Ssrc: { } remoteMedia, RtxSsrc: { } remoteRtx })
            {
                receive[remoteRtx] = new RtxReceiver(
                    remoteMedia,
                    rtxFor.ToFrozenDictionary(static p => p.Value, static p => p.Key)
                );
                if (nack)
                {
                    _ = repairable.Add(remoteMedia);
                }
            }
            else if (section is { Ssrc: null } && section.Direction != SdpDirection.RecvOnly)
            {
                unsignalled.Add(
                    new UnsignalledRepair(
                        media.Mid,
                        rtxFor.Keys.ToFrozenSet(),
                        rtxFor.ToFrozenDictionary(static p => p.Value, static p => p.Key),
                        Nack: nack
                    )
                );
            }
        }

        Volatile.Write(
            ref _rtx,
            new RtxConfiguration(
                send.ToFrozenDictionary(),
                receive.ToFrozenDictionary(),
                repairable.ToFrozenSet()
            )
            {
                Unsignalled = [.. unsignalled],
            }
        );
        LogRtx(send.Count, receive.Count);
    }

    // The codecs this endpoint can handle for a kind, taken from the configured offer lines.
    private ImmutableArray<SdpCodec> LocalCodecsFor(SdpMediaKind kind)
    {
        foreach (MediaLine line in _options.Media)
        {
            if (line.Kind == kind)
            {
                return line.Codecs;
            }
        }

        return [];
    }

    // Two codecs are the same format when the encoding name (case-insensitive) and clock rate agree. Payload
    // types may differ between offer and local config; the answer keeps the offerer's.
    // The same codec: name and clock, and for H.264 the same packetization mode (RFC 6184 section 8.1).
    // The same codec: name and clock rate, and the parameters its payload format says must agree.
    private bool CodecsMatch(SdpCodec local, SdpCodec remote) =>
        string.Equals(local.EncodingName, remote.EncodingName, StringComparison.OrdinalIgnoreCase)
        && local.ClockRate == remote.ClockRate
        && (
            !_options.PayloadFormats.TryGet(local.EncodingName, out RtpPayloadFormat? format)
            || format.AreCompatible(local.FormatParameters, remote.FormatParameters)
        );

    // What this endpoint does on a kind of media, from its lines; send and receive when it has none.
    private SdpDirection LocalDirectionFor(SdpMediaKind kind) =>
        _options.Media.FirstOrDefault(l => l.Kind == kind)?.Direction ?? SdpDirection.SendRecv;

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

    [LoggerMessage(
        EventId = 1102,
        Level = LogLevel.Debug,
        Message = "Retransmission negotiated: this side repairs {Sent} streams and asks for repairs of {Received}."
    )]
    private partial void LogRtx(int sent, int received);

    [LoggerMessage(
        EventId = 1104,
        Level = LogLevel.Debug,
        Message = "FlexFEC negotiated: this side protects its video {Sends}, recovers the peer's {Receives}."
    )]
    private partial void LogFec(bool sends, bool receives);

    [LoggerMessage(
        EventId = 1105,
        Level = LogLevel.Debug,
        Message = "Loss repair: FEC group {Group} (0 is off) at loss {Loss:P1}, round trip {RoundTrip}"
    )]
    private partial void LogRecoveryPlan(int group, double loss, TimeSpan roundTrip);

    // Repairs of one of this endpoint's media streams: the RTX SSRC, and the rtx payload type for each
    // media payload type.
    private sealed record RtxSender(uint Ssrc, FrozenDictionary<byte, byte> PayloadTypes);

    // The peer's repairs of one of its media streams: the media SSRC, and the original payload type for
    // each rtx payload type.
    private sealed record RtxReceiver(
        uint MediaSsrc,
        FrozenDictionary<byte, byte> OriginalPayloadTypes
    );

    private sealed record RtxConfiguration(
        FrozenDictionary<uint, RtxSender> Send,
        FrozenDictionary<uint, RtxReceiver> Receive,
        FrozenSet<uint> Repairable
    )
    {
        public static RtxConfiguration None { get; } = new([], [], []);

        // Sections whose SSRCs are learned from the packets.
        public ImmutableArray<UnsignalledRepair> Unsignalled { get; init; } = [];
    }

    // What identifies the DTLS association the first exchange agreed (RFC 8842 section 3.1).
    private sealed record DtlsAssociation(
        string? RemoteTlsId,
        DtlsFingerprint[] RemoteFingerprints,
        DtlsRole Role
    )
    {
        public bool AskedToChange(SdpMediaDescription remote, DtlsRole role) =>
            role != Role
            || (RemoteTlsId is not null && remote.TlsId is not null && remote.TlsId != RemoteTlsId)
            || !RemoteFingerprints.ToHashSet().SetEquals(remote.Fingerprints);
    }
}
