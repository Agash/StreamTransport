using System.Runtime.ExceptionServices;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Sessions;

/// <summary>
/// A media session with one peer over a transport. It offers the registered codecs the endpoints need, and
/// once the transport connects starts sending each source and receiving for each sink as agreed.
/// </summary>
internal sealed partial class MediaSession : IMediaSession
{
    private readonly MediaSessionRole _role;
    private readonly MediaEndpoints _endpoints;
    private readonly StreamTransportMetrics _metrics;
    private readonly ILogger _logger;
    private readonly IMediaTransport _transport;
    private readonly SessionOffer _offer;
    private readonly SessionSender _sender;
    private readonly SessionReceiver _receiver;
    private readonly ConnectMeasurement _measurement;
    private readonly TaskCompletionSource _connected = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    // Connecting, and what ends it when the session closes first.
    private readonly CancellationTokenSource _closing = new();
    private Task _connect = Task.CompletedTask;
    private int _disposed;

    public MediaSession(
        ISignalingChannel signaling,
        MediaSessionRole role,
        MediaEndpoints endpoints,
        MediaSessionOptions options,
        SessionServices services
    )
    {
        if (!endpoints.HasVideo && !endpoints.HasAudio)
        {
            throw new ArgumentException(
                "A session needs a video or audio source or sink.",
                nameof(endpoints)
            );
        }

        _role = role;
        _endpoints = endpoints;
        _metrics = services.Metrics;
        _logger = services.Loggers.CreateLogger<MediaSession>();
        _transport = services.Transports.Create(signaling, role, options.Transport);
        _offer = new SessionOffer(endpoints, options, services.Codecs);
        _sender = new SessionSender(endpoints, options, services, _transport, _logger);
        _receiver = new SessionReceiver(endpoints, options, services, _transport, _logger);
        _measurement = new ConnectMeasurement(role, services.Clock, services.Metrics);
        _receiver.AudioLevelReceived += (_, level) => AudioLevelReceived?.Invoke(this, level);
        _receiver.VideoFrameTimed += (_, report) => VideoFrameTimed?.Invoke(this, report);
        _transport.CapacityChanged += (_, capacity) => _sender.Adapt(capacity);
        _transport.StateChanged += OnStateChanged;
        _transport.KeyframeRequested += OnKeyframeRequested;
        _transport.CircuitBreakerChanged += OnCircuitBreaker;
        _metrics.SessionsActive.Add(1, StreamTransportMetrics.Role(role));
    }

    public event EventHandler<TransportState>? StateChanged;

    public event EventHandler<CircuitBreakerState>? CircuitBreakerChanged;

    public event EventHandler<AudioLevel>? AudioLevelReceived;

    public event EventHandler<VideoFrameTimingReport>? VideoFrameTimed;

    public Task Connected => _connected.Task;

    public TransportState State => _transport.State;

    public TransportStatistics Transport => _transport.Statistics;

    /// <inheritdoc/>
    public MediaRoute? Route => _transport.Route;

    public MediaSessionStatistics Statistics =>
        new(
            _sender.VideoFramesSent,
            _sender.AudioFramesSent,
            _receiver.Audio?.FramesDecoded ?? 0,
            _sender.VideoFramesDropped,
            _receiver.Video?.FramesDecoded ?? 0,
            _receiver.Video?.FramesFailed ?? 0,
            _receiver.Video?.FramesSkipped ?? 0,
            _receiver.Playout.VideoFramesLate,
            _receiver.Audio?.Concealed ?? 0,
            _receiver.Audio?.Recovered ?? 0,
            _receiver.Playout.CurrentDelay,
            _receiver.Playout.AvSyncOffset,
            _receiver.Playout.AudioOutputOffset
        );

    public TimeSpan? AudioOutputOffset
    {
        get => _receiver.AudioOutputOffset;
        set => _receiver.AudioOutputOffset = value;
    }

    /// <summary>Gets how the video's alpha travels, as negotiated; none until the media is built.</summary>
    internal AlphaLayout VideoAlpha { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _measurement.Start(_endpoints);

        // ! The state is the object the callback was registered with.
        _ = _connected.Task.ContinueWith(
            static (task, state) => ((ConnectMeasurement)state!).Settle(task),
            _measurement,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );

        LogStarting(_role, _endpoints.HasVideo, _endpoints.HasAudio);
        _connect = ConnectAsync(cancellationToken);
        return Task.CompletedTask;
    }

    public bool TryResumeTransmission() => _transport.TryResume();

    public ValueTask<bool> LimitReceivedVideoAsync(
        long? bitsPerSecond,
        CancellationToken cancellationToken = default
    ) => _transport.RequestReceiveLimitAsync(bitsPerSecond, cancellationToken);

    public Task RestartTransportAsync(CancellationToken cancellationToken = default) =>
        _transport.RestartAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // The streams are built when connecting ends, so it ends before they are disposed.
        await _closing.CancelAsync().ConfigureAwait(false);
        await _connect.ConfigureAwait(false);
        _metrics.SessionsActive.Add(-1, StreamTransportMetrics.Role(_role));
        await _sender.DisposeAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
        await _receiver.DisposeAsync().ConfigureAwait(false);
        _ = _connected.TrySetCanceled();
        _measurement.Dispose();
        _closing.Dispose();
        LogStopped();
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _closing.Token
        );
        try
        {
            NegotiatedMedia media = await _transport
                .ConnectAsync(_offer.Build(), _receiver, ends.Token)
                .ConfigureAwait(false);
            ends.Token.ThrowIfCancellationRequested();
            BuildStreams(media);
            _ = _connected.TrySetResult();
        }
        catch (OperationCanceledException)
        {
            _ = _connected.TrySetCanceled(ends.Token);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogStreamsFailed(exception);
            _ = _connected.TrySetException(exception);
        }
    }

    // Builds the streams from what was agreed. Each media stands alone: a source or sink that cannot start
    // (a machine with no microphone) loses its own media and the others still flow; the session fails only
    // when none of them could be built.
    private void BuildStreams(NegotiatedMedia media)
    {
        if (!media.Synchronized && media.Video is not null && media.Audio is not null)
        {
            LogNotSynchronized();
            _receiver.SeparateVideo();
        }

        int built = 0;
        Exception? failure = null;
        if (media.Video is { } video)
        {
            try
            {
                VideoAlpha = video.Alpha;
                if (video.Alpha != AlphaLayout.None)
                {
                    LogAlpha(video.Alpha, video.Encode.Codec);
                }

                _sender.Start(video);
                _receiver.Start(video);
                built++;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogMediaFailed(exception, "video");
                failure = exception;
            }
        }

        if (media.Audio is { } audio)
        {
            try
            {
                _sender.Start(audio);
                _receiver.Start(audio);
                built++;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogMediaFailed(exception, "audio");
                failure ??= exception;
            }
        }

        if (built == 0 && failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    private void OnStateChanged(object? sender, TransportState state)
    {
        LogState(state);
        StateChanged?.Invoke(this, state);
    }

    private void OnKeyframeRequested(object? sender, EventArgs e)
    {
        _metrics.KeyframeRequests.Add(1, StreamTransportMetrics.Direction("received"));
        _sender.RequestKeyframe();
    }

    private void OnCircuitBreaker(object? sender, CircuitBreakerState state)
    {
        LogCircuitBreaker(state);
        CircuitBreakerChanged?.Invoke(this, state);
    }

    [LoggerMessage(
        2100,
        LogLevel.Information,
        "Media session starting as {Role} (video {Video}, audio {Audio})."
    )]
    private partial void LogStarting(MediaSessionRole role, bool video, bool audio);

    [LoggerMessage(2101, LogLevel.Debug, "Transport {State}.")]
    private partial void LogState(TransportState state);

    [LoggerMessage(
        2104,
        LogLevel.Error,
        "The media streams could not be built for the negotiated media."
    )]
    private partial void LogStreamsFailed(Exception exception);

    [LoggerMessage(
        2112,
        LogLevel.Error,
        "The {Kind} stream could not be built; the session goes on without it."
    )]
    private partial void LogMediaFailed(Exception exception, string kind);

    [LoggerMessage(2113, LogLevel.Information, "Video alpha travels as {Alpha} in {Codec}.")]
    private partial void LogAlpha(AlphaLayout alpha, VideoCodecId codec);

    [LoggerMessage(2114, LogLevel.Warning, "Circuit breaker {State}.")]
    private partial void LogCircuitBreaker(CircuitBreakerState state);

    [LoggerMessage(
        2115,
        LogLevel.Information,
        "The peer's audio and video are not in one MediaStream or under one CNAME; each plays out on its own."
    )]
    private partial void LogNotSynchronized();

    [LoggerMessage(2111, LogLevel.Information, "Media session stopped.")]
    private partial void LogStopped();
}
