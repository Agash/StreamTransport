using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Rtp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// A session's media over one WebRTC peer connection: connects it over the signaling channel, packetizes sent
/// frames as RTP, and hands received RTP to the stream that assembles it.
/// </summary>
/// <param name="signaling">The channel to the peer.</param>
/// <param name="role">Which side offers.</param>
/// <param name="options">The transport's options.</param>
/// <param name="services">What the host's transports share.</param>
internal sealed partial class WebRtcMediaTransport(
    ISignalingChannel signaling,
    MediaSessionRole role,
    WebRtcTransportOptions options,
    WebRtcTransportServices services
) : IMediaTransport
{
    private readonly ILogger _logger = services.Loggers.CreateLogger<WebRtcMediaTransport>();
    private readonly TaskCompletionSource<NegotiatedMedia> _connected = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    // What is made while connecting is let go of by the close, or at once when the transport closed meanwhile.
    private readonly Lock _gate = new();
    private readonly List<IDisposable> _registrations = [];
    private bool _disposed;

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "DisposeAsync disposes it, through the local it is read into."
    )]
    private PeerConnection? _connection;
    private DescriptionExchange? _descriptions;
    private TransportStreams? _streams;
    private int _started;

    public event EventHandler<TransportState>? StateChanged;

    public event EventHandler<CapacityEstimate>? CapacityChanged;

    public event EventHandler? KeyframeRequested;

    public event EventHandler<CircuitBreakerState>? CircuitBreakerChanged;

    public TransportState State =>
        _connection?.State switch
        {
            null or PeerConnectionState.New => TransportState.New,
            PeerConnectionState.Connecting => TransportState.Connecting,
            PeerConnectionState.Connected => TransportState.Connected,
            PeerConnectionState.Disconnected => TransportState.Disconnected,
            PeerConnectionState.Failed => TransportState.Failed,
            _ => TransportState.Closed,
        };

    public CapacityEstimate Capacity => _connection?.CurrentCapacity ?? default;

    public MediaRoute? Route =>
        _connection?.SelectedPath is { } path
            ? new MediaRoute(path.Local, path.Remote, path.IsRelayed)
            : null;

    public TransportStatistics Statistics
    {
        get
        {
            if (_connection is not { } connection)
            {
                return default;
            }

            TransportLossStats loss = connection.CurrentLossStats;
            return new TransportStatistics(
                connection.CurrentCapacity,
                connection.CurrentHealth.LossRate,
                loss.MediaPacketsSent,
                loss.RtxPacketsSent,
                loss.NackSequencesRequested,
                loss.RtxPacketsRecovered,
                loss.KeyframeRequestsSent,
                connection.CircuitBreakerState,
                connection.SenderClockOffset
            );
        }
    }

    public async Task<NegotiatedMedia> ConnectAsync(
        MediaOffer offer,
        IReceivedMediaConsumer receiver,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(receiver);
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("The transport is already connecting.");
        }

        (ImmutableArray<IPEndPoint> stun, ImmutableArray<string> unresolved) = await StunServers
            .ResolveAsync(options.IceServers, cancellationToken)
            .ConfigureAwait(false);
        foreach (string url in unresolved)
        {
            LogStunUnresolved(url);
        }

        PeerConnectionOptions connectionOptions = new ConnectionOptions(
            options,
            services.PayloadFormats
        ).For(offer, stun, StunServers.Turn(options.IceServers));
        (PeerConnection connection, DescriptionExchange descriptions) = Open(
            connectionOptions,
            offer,
            receiver
        );
        Keep(await signaling.ConnectAsync(descriptions, cancellationToken).ConfigureAwait(false));
        if (services.Mobility is { } mobility)
        {
            Keep(mobility.Register(connection.TriggerNetworkRecovery));
        }

        if (role == MediaSessionRole.Offerer)
        {
            await descriptions.OfferAsync(cancellationToken).ConfigureAwait(false);
        }

        // ! The state is the object the callback was registered with.
        await using ConfiguredAsyncDisposable cancel = cancellationToken
            .Register(
                static state => ((TaskCompletionSource<NegotiatedMedia>)state!).TrySetCanceled(),
                _connected
            )
            .ConfigureAwait(false);
        return await _connected.Task.ConfigureAwait(false);
    }

    public long SentBytes(TrafficClass trafficClass) => _connection?.SentBytes(trafficClass) ?? 0;

    public bool TrySendVideo(
        in EncodedVideoFrame frame,
        NtpTime? capture,
        FrameSendTiming? timing
    ) => _streams?.TrySend(in frame, capture, timing) ?? false;

    public bool TrySendAudio(in EncodedAudioFrame frame, NtpTime? capture) =>
        _streams?.TrySend(in frame, capture) ?? false;

    public void RequestKeyframe() => _streams?.RequestKeyframe();

    public bool TryResume() => _connection?.TryResumeTransmission() ?? true;

    public ValueTask<bool> RequestReceiveLimitAsync(
        long? bitsPerSecond,
        CancellationToken cancellationToken = default
    ) =>
        _connection is { } connection && _streams?.ReceivedVideoSsrc is { } ssrc
            ? connection.RequestSendLimitAsync(ssrc, bitsPerSecond, cancellationToken)
            : ValueTask.FromResult(false);

    public Task RestartAsync(CancellationToken cancellationToken = default) =>
        _descriptions?.RestartAsync(cancellationToken) ?? Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        IDisposable[] registrations;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            registrations = [.. _registrations];
        }

        foreach (IDisposable registration in registrations)
        {
            registration.Dispose();
        }

        if (_connection is { } connection)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        _streams?.Dispose();
        _ = _connected.TrySetCanceled();
    }

    // Makes the connection, unless the transport was closed while its servers resolved.
    private (PeerConnection Connection, DescriptionExchange Descriptions) Open(
        PeerConnectionOptions connectionOptions,
        MediaOffer offer,
        IReceivedMediaConsumer receiver
    )
    {
        PeerConnection connection;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            connection = services.Connections.Create(connectionOptions);
            _connection = connection;
        }

        DescriptionExchange descriptions = new(signaling, connection, _logger);
        _descriptions = descriptions;
        descriptions.Failed += (_, exception) => _connected.TrySetException(exception);
        connection.StateChanged += (_, state) => OnState(connection, state, offer, receiver);
        connection.RtpReceived += (_, packet) => _streams?.OnPacket(packet);
        connection.SenderReportReceived += (_, report) => _streams?.OnSenderReport(report);
        connection.KeyframeRequested += (_, _) => KeyframeRequested?.Invoke(this, EventArgs.Empty);
        connection.CapacityChanged += (_, estimate) => CapacityChanged?.Invoke(this, estimate);
        connection.CircuitBreakerChanged += (_, change) =>
            CircuitBreakerChanged?.Invoke(this, change.State);
        if (role == MediaSessionRole.Offerer)
        {
            // The path was lost with its credentials spent: the offering side restarts ICE, which the signaling
            // carries to the peer (a WHIP client by PATCH); the answering side waits for that restart.
            connection.ConnectivityLost += (_, _) => _ = descriptions.RestartAfterLossAsync();
        }

        return (connection, descriptions);
    }

    private void Keep(IDisposable registration)
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _registrations.Add(registration);
                return;
            }
        }

        registration.Dispose();
    }

    private void OnState(
        PeerConnection connection,
        PeerConnectionState state,
        MediaOffer offer,
        IReceivedMediaConsumer receiver
    )
    {
        LogState(state);
        if (state == PeerConnectionState.Connected && !_connected.Task.IsCompleted)
        {
            try
            {
                _ = _connected.TrySetResult(StartStreams(connection, offer, receiver));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogStreamsFailed(exception);
                _ = _connected.TrySetException(exception);
            }
        }
        else if (state is PeerConnectionState.Failed or PeerConnectionState.Closed)
        {
            _ = _connected.TrySetException(
                new InvalidOperationException(
                    state == PeerConnectionState.Failed
                        ? "The peer connection failed before media could flow."
                        : "The peer connection closed before media could flow."
                )
            );
        }

        StateChanged?.Invoke(this, State);
    }

    // The writers and receivers for what was agreed.
    private NegotiatedMedia StartStreams(
        PeerConnection connection,
        MediaOffer offer,
        IReceivedMediaConsumer receiver
    )
    {
        AgreedMedia agreed = MediaAgreement.Read(
            connection.NegotiatedMedia,
            offer,
            services.PayloadFormats,
            _logger
        );
        TransportStreams streams = new(
            connection,
            offer,
            agreed,
            options.RequestedPlayoutDelay,
            receiver,
            services.Connections.TimeProvider,
            _logger
        );
        streams.KeyframeWanted += (_, _) => KeyframeRequested?.Invoke(this, EventArgs.Empty);
        _streams = streams;
        return agreed.Media;
    }

    [LoggerMessage(1160, LogLevel.Debug, "Peer connection {State}.")]
    private partial void LogState(PeerConnectionState state);

    [LoggerMessage(
        1217,
        LogLevel.Error,
        "The streams for the media both sides agreed could not be started."
    )]
    private partial void LogStreamsFailed(Exception exception);

    [LoggerMessage(1168, LogLevel.Warning, "The STUN server {Url} did not resolve; it is skipped.")]
    private partial void LogStunUnresolved(string url);
}
