using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Congestion;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Srtp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// The connection's RTP session (RFC 3550): what it sends and receives, the control packets both ways, loss repair,
/// and the rate everything keeps to. It makes the parts and wires them; each does its own job.
/// </summary>
internal sealed partial class RtpSession : IAsyncDisposable
{
    // UDP over IPv4 and the largest SRTP tag: what each packet costs the budget beyond itself.
    private static readonly int _packetOverhead = 28 + SrtpSession.MaxProtectionOverhead;

    // How often the controller adapts by itself.
    private static readonly TimeSpan _processInterval = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan _feedbackInterval = TimeSpan.FromMicroseconds(
        CongestionFeedbackGenerator.MinimumSpacingMicros
    );

    private readonly ConnectionCore _core;
    private readonly RtpSources _sources;
    private readonly StreamSections _sections;
    private readonly RtcpChannel _channel;
    private readonly RepairStreams _repairs;
    private readonly Retransmitter _retransmitter;
    private readonly FecProtector _protector;
    private readonly FecRestorer _restorer = new();
    private readonly TransportSequencer _sequencer = new();
    private readonly CongestionFeedbackGenerator _feedback;
    private readonly RecoveryPlanner _planner;
    private readonly PathMtuProber _prober;
    private readonly RtpSender _sender;
    private readonly RtcpReceiver _rtcp;
    private SessionAgreement _agreement = SessionAgreement.None;
    private ITimer? _feedbackTimer;
    private ITimer? _processTimer;

    /// <summary>Initializes a new instance of the <see cref="RtpSession"/> class.</summary>
    /// <param name="core">What the connection shares.</param>
    /// <param name="controller">The congestion controller; null for a side that only receives.</param>
    /// <param name="loggerFactory">Makes the pacer's logger.</param>
    [SuppressMessage(
        "Maintainability",
        "CA1506",
        Justification = "The one place the session's parts are made and wired; each part knows only the ones it is given."
    )]
    public RtpSession(
        ConnectionCore core,
        ICongestionController? controller,
        ILoggerFactory loggerFactory
    )
    {
        _core = core;
        PeerConnectionOptions options = core.Options;
        ILogger logger = core.Logger;

        // Path MTU discovery adapts what a sender sends, so it runs with the sender's controller.
        PathMtu = new PathMtuSearches(options.PathMtu, enabled: controller is not null, logger);
        _sources = new RtpSources(logger);
        _sections = new StreamSections(core.Streams, logger);
        Breakers = new StreamBreakers(options.CircuitBreaker, core.Clock, core.Ice, logger);
        _channel = new RtcpChannel(core.Secure, core.Ice, core.Streams, core.Cname, logger);
        Collisions = new SsrcCollisions(
            core.Streams,
            _sources,
            Breakers,
            _sections,
            _channel,
            logger
        );
        Keyframes = new KeyframeRequests(_channel, core.Streams, _sections, logger);
        Limits = new SendLimits(_channel, core.Streams, _sections, logger);
        Nacks = new NackRequester(
            core.Clock,
            core.Ice,
            _channel,
            _sections,
            Keyframes,
            core.Metrics
        );
        Reporter = new RtcpReporter(core, _channel, _sources, _sections, Breakers);
        _feedback = new CongestionFeedbackGenerator(core.Clock, _channel, core.Streams);
        _repairs = new RepairStreams(core.Streams, logger);
        _retransmitter = new Retransmitter(_repairs, core.Streams, core.Ice, core.Clock, Enqueue);
        _protector = new FecProtector(options.Recovery, core.Clock, core.Streams, core.Metrics);
        _planner = new RecoveryPlanner(options, core.Clock, _protector, _retransmitter, logger);
        _prober = new PathMtuProber(
            PathMtu,
            _retransmitter,
            _sequencer,
            core.Secure,
            core.Clock,
            Enqueue
        );
        if (controller is not null)
        {
            Ecn = new EcnMarking(controller, logger);
            Congestion = new CongestionControl(controller, core.Clock, Ecn, PathMtu, logger);
            Congestion.Estimated += (_, estimate) => OnEstimate(estimate);
            Limits.Changed += (_, _) => OnEstimate(Congestion.Current);
        }

        var marking = new DiffServMarking(options.NetworkPriority, logger);
        Breakers.Changed += (_, change) => marking.OnBreaker(change);
        _sender = new RtpSender(
            core,
            _sections,
            new RtpDeparture(
                core.Streams,
                core.Clock,
                _sequencer,
                _retransmitter,
                _protector,
                Enqueue
            ),
            Breakers,
            _sources,
            marking,
            PathMtu,
            Congestion,
            Enqueue
        );
        Receiver = new RtpReceiver(
            core,
            _sources,
            Collisions,
            _feedback,
            _repairs,
            Nacks,
            _restorer,
            _sections
        );
        _rtcp = new RtcpReceiver(
            core,
            _sources,
            Breakers,
            Keyframes,
            _retransmitter,
            Limits,
            Reporter,
            Collisions,
            Congestion
        );
        Pacer = new Pacer(
            _sender.TransmitAsync,
            _packetOverhead,
            core.Clock.Time,
            loggerFactory.CreateLogger<Pacer>()
        )
        {
            BitsPerSecond = Math.Max(0, controller?.Current.PacingBitsPerSecond ?? 0),
            Gate = Congestion is { } congestion ? congestion.MayTransmit : null,
        };
    }

    /// <summary>Raised with each new estimate, held to the peer's limits and the breakers' cap.</summary>
    public event EventHandler<CapacityEstimate>? CapacityChanged;

    /// <summary>Gets the pacer everything is sent through.</summary>
    public Pacer Pacer { get; }

    /// <summary>Gets the path MTU searches.</summary>
    public PathMtuSearches PathMtu { get; }

    /// <summary>Gets the circuit breakers.</summary>
    public StreamBreakers Breakers { get; }

    /// <summary>Gets the SSRC collisions.</summary>
    public SsrcCollisions Collisions { get; }

    /// <summary>Gets the keyframe requests.</summary>
    public KeyframeRequests Keyframes { get; }

    /// <summary>Gets the peer's limits.</summary>
    public SendLimits Limits { get; }

    /// <summary>Gets the requests for lost packets.</summary>
    public NackRequester Nacks { get; }

    /// <summary>Gets the reports.</summary>
    public RtcpReporter Reporter { get; }

    /// <summary>Gets the receiver.</summary>
    public RtpReceiver Receiver { get; }

    /// <summary>Gets congestion control; null without a controller.</summary>
    public CongestionControl? Congestion { get; }

    /// <summary>Gets ECN marking; null without a controller.</summary>
    public EcnMarking? Ecn { get; }

    /// <summary>Gets what the last exchange agreed.</summary>
    public SessionAgreement Agreement => Volatile.Read(ref _agreement);

    /// <summary>
    /// Gets the largest RTP payload that fits the path MTU with everything a packet and its repairs add: the header
    /// and the largest extension block the agreed extensions make, the SRTP tag, an RTX sequence number, a FlexFEC
    /// repair's CSRC and header for the longest group, and the transport-wide sequence number, which a repair
    /// carries twice: its own and that of the packet it protects.
    /// </summary>
    public int MaximumPayloadSize
    {
        get
        {
            int numbered = _sequencer.IsActive ? TransportSequencer.Room : 0;
            int repair = _protector.IsActive ? _protector.RepairOverhead + numbered : 0;
            return PathMtu.MaximumDatagramSize
                - RtpPacket.FixedHeaderLength
                - Agreement.Extensions.MaximumBlockLength
                - SrtpSession.MaxProtectionOverhead
                - Retransmitter.OriginalSequenceLength
                - numbered
                - repair;
        }
    }

    /// <summary>Gets the loss-recovery counters.</summary>
    public TransportLossStats LossStats =>
        new(
            _sender.MediaPackets,
            _sender.Retransmissions,
            Nacks.Requested,
            Receiver.Recovered,
            Keyframes.Sent
        );

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement)
    {
        Volatile.Write(ref _agreement, agreement);
        _core.Secure.Configure(agreement.SendsCryptex, agreement.Extensions.Encrypted);
        _sources.Apply(agreement);
        _sections.Apply(agreement);
        _channel.Apply(agreement);
        Reporter.Apply(agreement);
        Keyframes.Apply(agreement);
        Limits.Apply(agreement);
        _feedback.Apply(agreement);
        _repairs.Apply(agreement);
        var fec = FecConfiguration.From(agreement, _core.Streams);
        _protector.Apply(fec.Send);
        _restorer.Apply(fec.Receive);
        LogFec(_core.Logger, fec.Send is not null, fec.Receive is not null);
        _sequencer.Apply(agreement);
        _prober.Apply(agreement);
        Congestion?.Apply(agreement);
        _sender.Apply(agreement);
        Receiver.Apply(agreement);
    }

    /// <summary>Starts reports, feedback and the controller's own adaptation, once media can flow.</summary>
    public void Start()
    {
        Reporter.Start();
        TimeProvider time = _core.Clock.Time;
        _feedbackTimer ??= time.CreateTimer(
            _ => OnFeedbackTick(),
            state: null,
            _feedbackInterval,
            _feedbackInterval
        );
        if (Congestion is { } congestion)
        {
            _processTimer ??= time.CreateTimer(
                _ => OnProcessTick(congestion),
                state: null,
                _processInterval,
                _processInterval
            );
        }
    }

    /// <summary>Queues a media payload.</summary>
    /// <param name="payloadType">The payload type.</param>
    /// <param name="ssrc">The SSRC the stream was set up with.</param>
    /// <param name="timestamp">The RTP timestamp.</param>
    /// <param name="marker">The marker bit.</param>
    /// <param name="payload">The payload.</param>
    /// <param name="extensions">The header extension values, of those agreed.</param>
    /// <returns>False when nothing can be sent.</returns>
    public bool TrySend(
        byte payloadType,
        uint ssrc,
        uint timestamp,
        bool marker,
        ReadOnlySpan<byte> payload,
        RtpExtensionValues extensions
    ) => _sender.TryQueue(payloadType, ssrc, timestamp, marker, payload, extensions);

    /// <summary>Takes an RTP or RTCP datagram (RFC 7983 section 7, RFC 5761 section 4).</summary>
    /// <param name="datagram">The datagram, opened in place.</param>
    public void Receive(IceDatagram datagram)
    {
        if (datagram.Data.Length < 2)
        {
            return;
        }

        if ((datagram.Data.Span[1] & 0x7F) is >= 64 and <= 95)
        {
            _rtcp.Receive(datagram.Data.Span);
        }
        else
        {
            Receiver.Receive(datagram.Data, datagram.Ecn);
        }
    }

    /// <summary>
    /// Follows media to another path. Without one nothing is sent, as when libwebrtc's transport is not writable: the
    /// capacity is zero, which stops the encoder, and what waited is dropped, so the next path starts with live media.
    /// </summary>
    /// <param name="path">The path; null when it was lost and no other is up.</param>
    public void OnPathChanged(IcePath? path)
    {
        _sender.IsPaused = path is null;
        Breakers.OnPathChanged(path);
        if (path is { } selected)
        {
            Congestion?.OnPathChanged(selected, _core.Ice.RoundTrip);
            PathMtu.Select(selected);
        }
        else
        {
            _ = Pacer.Discard();
            _retransmitter.Forget();
        }

        if (Congestion is { } congestion)
        {
            OnEstimate(congestion.Current);
        }
    }

    /// <summary>
    /// Drops the video that waits, for a keyframe to replace. Repairs of what was sent before go with it: they would
    /// show an old picture once more, just before the new one.
    /// </summary>
    /// <returns>How many packets were dropped.</returns>
    public int DiscardVideo()
    {
        _retransmitter.Forget();
        return Pacer.DiscardVideo();
    }

    /// <summary>Stops sending, and says goodbye to the peer.</summary>
    /// <returns>A task that completes when nothing more is sent.</returns>
    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "The timers stop first, so nothing new is queued while the pacer ends."
    )]
    public async ValueTask DisposeAsync()
    {
        if (_feedbackTimer is { } feedback)
        {
            await feedback.DisposeAsync().ConfigureAwait(false);
        }

        if (_processTimer is { } process)
        {
            await process.DisposeAsync().ConfigureAwait(false);
        }

        await Pacer.DisposeAsync().ConfigureAwait(false);
        await Reporter.DisposeAsync().ConfigureAwait(false);
    }

    [LoggerMessage(
        EventId = 1104,
        Level = LogLevel.Debug,
        Message = "FlexFEC negotiated: this side protects its video {Sends}, recovers the peer's {Receives}."
    )]
    private static partial void LogFec(ILogger logger, bool sends, bool receives);

    private void Enqueue(PacedPacket packet) => Pacer.Enqueue(packet);

    // A new estimate retunes the pacer here, so media and repairs follow it, then the media layer.
    private void OnEstimate(CapacityEstimate estimate)
    {
        estimate = Limits.Cap(Breakers.Cap(estimate));
        Pacer.BitsPerSecond = Math.Max(0, estimate.PacingBitsPerSecond);

        // Feedback may have opened the send window.
        Pacer.Wake();
        CapacityChanged?.Invoke(
            this,
            _sender.IsPaused ? estimate with { TargetBitsPerSecond = 0 } : estimate
        );
    }

    private void OnFeedbackTick()
    {
        _feedback.OnTick();
        Nacks.OnTick();
        Breakers.OnTick();
    }

    private void OnProcessTick(CongestionControl congestion)
    {
        congestion.OnTick();
        _planner.OnTick(congestion.Current, congestion.LossRate);
        _prober.OnTick();
    }
}
