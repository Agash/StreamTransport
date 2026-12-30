using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Streams;
using Agash.StreamTransport.Sync;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Sessions;

/// <summary>
/// A media session with one peer over a transport. It offers the registered codecs the endpoints need, and
/// once the transport connects builds a send stream for each source and a receive stream for each sink
/// from what was agreed. The transport's capacity, less what audio and loss recovery take, is the video
/// encoder's target; keyframe requests reach the encoder; received frames go to their stream.
/// </summary>
internal sealed partial class MediaSession : IMediaSession, IReceivedMediaConsumer
{
    private const long DefaultStartBitsPerSecond = 2_000_000;
    private const long MinimumVideoBitsPerSecond = 100_000;

    private static readonly TimeSpan _outputLatencyInterval = TimeSpan.FromSeconds(1);

    private readonly MediaSessionRole _role;
    private readonly MediaEndpoints _endpoints;
    private readonly MediaSessionOptions _options;
    private readonly SessionServices _services;
    private readonly IMediaTransport _transport;
    private readonly ILogger _logger;
    private readonly TaskCompletionSource _connected = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly Playout _playout;
    private readonly CaptureClock _captureClock;
    private readonly MediaRateAllocator _allocator;
    private readonly ITimer? _outputLatency;

    // The video's playout: the session's, unless the peer's audio and video are not played together.
    private Playout? _videoPlayout;
    private Activity? _connecting;

    // Connecting, and what ends it when the session closes first.
    private readonly CancellationTokenSource _closing = new();
    private Task _connect = Task.CompletedTask;
    private int _disposed;
    private VideoSendStream? _videoSend;
    private AudioSendStream? _audioSend;
    private int _audioBitsPerSecond;

    // The most video the peer takes (RFC 8829 section 5.10), or no limit.
    private long _videoSendLimit = long.MaxValue;
    private VideoReceiveStream? _videoReceive;
    private TransformedVideo? _transformed;
    private AudioReceiveStream? _audioReceive;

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
        _options = options;
        _services = services;
        _logger = services.Loggers.CreateLogger<MediaSession>();
        _playout = new Playout(options, services.Clock, _logger, services.Metrics);
        _captureClock = new CaptureClock(services.Clock);
        _transport = services.Transports.Create(signaling, role, options.Transport);
        _allocator = new MediaRateAllocator(_transport.SentBytes, services.Clock.TimeProvider);
        _transport.StateChanged += OnStateChanged;
        _transport.CapacityChanged += OnCapacity;
        _transport.KeyframeRequested += OnKeyframeRequested;
        _transport.CircuitBreakerChanged += OnCircuitBreaker;
        if (_endpoints.AudioSink is not null || _endpoints.VideoSink is not null)
        {
            // ! The state is the object the callback was registered with.
            _outputLatency = services.Clock.TimeProvider.CreateTimer(
                static state => ((MediaSession)state!).ApplyAudioOutputOffset(),
                this,
                TimeSpan.Zero,
                _outputLatencyInterval
            );
        }

        services.Metrics.SessionsActive.Add(1, StreamTransportMetrics.Role(role));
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
            _videoSend?.FramesSent ?? 0,
            _audioSend?.FramesSent ?? 0,
            _audioReceive?.FramesDecoded ?? 0,
            _videoSend?.FramesDropped ?? 0,
            _videoReceive?.FramesDecoded ?? 0,
            _videoReceive?.FramesFailed ?? 0,
            _videoReceive?.FramesSkipped ?? 0,
            _playout.VideoFramesLate,
            _audioReceive?.Concealed ?? 0,
            _audioReceive?.Recovered ?? 0,
            _playout.CurrentDelay,
            _playout.AvSyncOffset,
            _playout.AudioOutputOffset
        );

    public TimeSpan? AudioOutputOffset
    {
        get;
        set
        {
            field = value;
            ApplyAudioOutputOffset();
        }
    }

    /// <summary>Gets how the video's alpha travels, as negotiated; none until the media is built.</summary>
    internal AlphaLayout VideoAlpha { get; private set; }

    private bool SendsPackedAlpha =>
        _endpoints.VideoSource is not null
        && _options.Alpha
            is AlphaLayout.Layer
                or AlphaLayout.PackSideBySide
                or AlphaLayout.PackStacked;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // From here to media flowing, or to the failure, is one span and one measurement.
        _connecting = StreamTransportDiagnostics.ActivitySource.StartActivity(
            "streamtransport.session.connect"
        );
        _connecting?.SetTag(
            "streamtransport.session.role",
            _role == MediaSessionRole.Offerer ? "offerer" : "answerer"
        );
        _connecting?.SetTag("streamtransport.session.video", _endpoints.HasVideo);
        _connecting?.SetTag("streamtransport.session.audio", _endpoints.HasAudio);
        MediaTime started = _services.Clock.Now;
        // ! The state is the object the callback was registered with.
        _ = _connected.Task.ContinueWith(
            (task, state) => ((MediaSession)state!).OnConnectSettled(task, started),
            this,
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
        _services.Metrics.SessionsActive.Add(-1, StreamTransportMetrics.Role(_role));
        if (_outputLatency is not null)
        {
            await _outputLatency.DisposeAsync().ConfigureAwait(false);
        }

        if (_videoSend is not null)
        {
            await _videoSend.DisposeAsync().ConfigureAwait(false);
        }

        _audioSend?.Dispose();
        await _transport.DisposeAsync().ConfigureAwait(false);
        if (_videoReceive is not null)
        {
            await _videoReceive.DisposeAsync().ConfigureAwait(false);
        }

        if (_audioReceive is not null)
        {
            await _audioReceive.DisposeAsync().ConfigureAwait(false);
        }

        await _playout.DisposeAsync().ConfigureAwait(false);
        if (_videoPlayout is not null)
        {
            await _videoPlayout.DisposeAsync().ConfigureAwait(false);
        }

        _ = _connected.TrySetCanceled();
        _connecting?.Dispose();
        _closing.Dispose();
        LogStopped();
    }

    void IReceivedMediaConsumer.OnVideoFrame(
        EncodedFrameBuffer frame,
        bool keyframe,
        NtpTime? capture,
        VideoReceiveTiming? timing,
        VideoOrientation orientation
    )
    {
        if (Volatile.Read(ref _videoReceive) is { } stream)
        {
            stream.OnEncodedFrame(frame, keyframe, capture, timing, orientation);
        }
        else
        {
            frame.Dispose();
        }
    }

    void IReceivedMediaConsumer.OnPlayoutDelayRequested(PlayoutDelayRange range) =>
        _playout.Request(range);

    void IReceivedMediaConsumer.OnAudioPacket(
        EncodedFrameBuffer packet,
        long sequence,
        TimeSpan position,
        NtpTime? capture,
        AudioLevel? level
    )
    {
        if (level is { } heard)
        {
            AudioLevelReceived?.Invoke(this, heard);
        }

        if (Volatile.Read(ref _audioReceive) is { } stream)
        {
            stream.OnPacket(packet, sequence, position, capture);
        }
        else
        {
            packet.Dispose();
        }
    }

    private static bool Fits(VideoSize size, VideoSize most) =>
        most.Width <= 0 || (size.Width <= most.Width && size.Height <= most.Height);

    // The offset the playout uses: the application's, or the video sink's output latency less the audio
    // sink's. Sinks report theirs once running and as their buffers change, so it is read again every
    // second; a change under a millisecond is left alone, so playout does not jitter with the sinks'
    // buffer levels.
    private void ApplyAudioOutputOffset()
    {
        TimeSpan offset = AudioOutputOffset
            ?? (
                (_endpoints.VideoSink?.OutputLatency ?? TimeSpan.Zero)
                - (_endpoints.AudioSink?.OutputLatency ?? TimeSpan.Zero)
            );
        if ((offset - _playout.AudioOutputOffset).Duration() >= TimeSpan.FromMilliseconds(1))
        {
            _playout.AudioOutputOffset = offset;
        }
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
                .ConnectAsync(BuildOffer(), this, ends.Token)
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

    // What this side can send and take: the options' codecs that a registered codec encodes where there is a
    // source and decodes where there is a sink, in the options' order.
    private MediaOffer BuildOffer()
    {
        AudioOffer? audio = null;
        if (_endpoints.HasAudio)
        {
            audio = new AudioOffer(
                [
                    .. _options
                        .AudioCodecs.Where(c =>
                            (_endpoints.AudioSource is null || _services.Codecs.CanEncode(c))
                            && (_endpoints.AudioSink is null || _services.Codecs.CanDecode(c))
                        )
                        .Select(static c => new AudioCodecFormat(c)),
                ],
                _endpoints.AudioSource is not null,
                _endpoints.AudioSink is not null
            );
        }

        VideoOffer? video = null;
        if (_endpoints.HasVideo)
        {
            video = new VideoOffer(
                [
                    .. _options
                        .VideoCodecs.Where(c =>
                            (_endpoints.VideoSource is null || _services.Codecs.CanEncode(c))
                            && (_endpoints.VideoSink is null || _services.Codecs.CanDecode(c))
                        )
                        // A sender's alpha picture too big to pack for a codec (4K in H.264, whose
                        // encoders stop at 4096 columns and rows) puts that codec behind the ones it
                        // fits, in the profile's order otherwise.
                        .OrderBy(c => PacksInto(c) ? 0 : 1)
                        // A packed alpha frame is twice a picture's size, which a software encoder
                        // rarely keeps up with: among the codecs it fits, those with a hardware encoder
                        // come first.
                        .ThenBy(c => SendsPackedAlpha && !HardwareEncodes(c) ? 1 : 0)
                        .Select(c => new VideoCodecOffer(new VideoCodecFormat(c), AlphaWays(c))),
                ],
                _endpoints.VideoSource is not null,
                _endpoints.VideoSink is not null,
                _endpoints.VideoSink is null ? null : _options.MaximumReceiveVideoBitsPerSecond
            );
        }

        return new MediaOffer(video, audio);
    }

    // Builds the streams from what was agreed. Each media stands alone: a source or sink that cannot start
    // (a machine with no microphone) loses its own media and the others still flow; the session fails only
    // when none of them could be built.
    private void BuildStreams(NegotiatedMedia media)
    {
        if (!media.Synchronized && media.Video is not null && media.Audio is not null)
        {
            LogNotSynchronized();
            _videoPlayout = new Playout(_options, _services.Clock, _logger, _services.Metrics);
        }

        int built = 0;
        Exception? failure = null;
        if (media.Video is { } video)
        {
            try
            {
                BuildVideo(video);
                built++;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogMediaFailed(exception, "video");
                failure ??= exception;
            }
        }

        if (media.Audio is { } audio)
        {
            try
            {
                BuildAudio(audio);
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
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The session keeps the stream and disposes it when it closes."
    )]
    private void BuildVideo(NegotiatedVideo video)
    {
        VideoAlpha = video.Alpha;
        if (video.Alpha != AlphaLayout.None)
        {
            LogAlpha(video.Alpha, video.Encode.Codec);
        }

        if (_endpoints.VideoSource is { } source)
        {
            _videoSendLimit = video.SendLimitBitsPerSecond ?? long.MaxValue;
            long start = Math.Min(_transport.Capacity.TargetBitsPerSecond, _videoSendLimit);

            // The stream is encoded for what the receiver declared it decodes: its profile and level.
            _videoSend = new VideoSendStream(
                source,
                new VideoSendSetup(
                    video.Encode,
                    start > 0 ? start : Math.Min(DefaultStartBitsPerSecond, _videoSendLimit),
                    video.Alpha
                ),
                _services.Codecs,
                _options,
                SendVideo,
                _services.Clock,
                _services.Metrics,
                _logger
            );
        }

        if (_endpoints.VideoSink is { } sink)
        {
            Volatile.Write(
                ref _videoReceive,
                new VideoReceiveStream(
                    new VideoReceiveSetup(
                        video.Decode,
                        video.Alpha,
                        RequestKeyframe,
                        _endpoints.VideoReceiveTransform
                    ),
                    sink,
                    _services.Codecs,
                    _videoPlayout ?? _playout,
                    _services.Clock,
                    _services.Metrics,
                    _logger,
                    new VideoTimingSetup(
                        () => _transport.Statistics.SenderClockOffset,
                        OnVideoFrameTimed
                    )
                )
            );
        }
    }

    private void OnVideoFrameTimed(VideoFrameTimingReport report)
    {
        _services.Metrics.RecordTiming(report);
        VideoFrameTimed?.Invoke(this, report);
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The session keeps the stream and disposes it when it closes."
    )]
    private void BuildAudio(NegotiatedAudio audio)
    {
        if (_endpoints.AudioSource is { } source)
        {
            // The peer's limit lowers the encoder's rate (RFC 8829 section 5.10).
            _audioBitsPerSecond = (int)
                Math.Min(
                    _options.AudioBitsPerSecond,
                    audio.SendLimitBitsPerSecond ?? long.MaxValue
                );
            _audioSend = new AudioSendStream(
                source,
                audio.Format,
                _services.Codecs,
                _options with
                {
                    AudioBitsPerSecond = _audioBitsPerSecond,
                },
                SendAudio,
                _services.Metrics
            );
        }

        if (_endpoints.AudioSink is { } sink)
        {
            Volatile.Write(
                ref _audioReceive,
                new AudioReceiveStream(
                    audio.Format,
                    sink,
                    _services.Codecs,
                    _playout,
                    _services.Clock,
                    _services.Metrics,
                    _logger
                )
            );
        }
    }

    private void SendVideo(in EncodedVideoFrame frame, FrameSendTiming? timing)
    {
        if (_endpoints.VideoSendTransform is { } transform)
        {
            _transformed ??= new TransformedVideo(this);
            _transformed.Timing = timing;
            transform.Transform(in frame, _transformed);
            return;
        }

        _ = _transport.TrySendVideo(in frame, CaptureTime(frame.Timestamp), timing);
    }

    private void SendAudio(in EncodedAudioFrame frame) =>
        _ = _transport.TrySendAudio(in frame, CaptureTime(frame.Timestamp));

    // Only a capture time travels as one: abs-capture-time has no way to say a time was merely observed,
    // and a receiver lip-syncing on an observation would trust it as much as a capture.
    private NtpTime? CaptureTime(MediaTimestamp timestamp) =>
        timestamp.Kind == TimestampKind.Capture ? _captureClock.ToNtp(timestamp.Origin) : null;

    // The ways this side can carry alpha for a codec, most preferred first. A sender lists them when its
    // options ask for alpha: the codec's alpha layer first when that is preferred and an encoder codes it,
    // then the packings. A receiver lists what it can take: the layer when a decoder decodes it, and both
    // packings.
    private ImmutableArray<AlphaLayout> AlphaWays(VideoCodecId codec)
    {
        if (_endpoints.VideoSource is { } source)
        {
            ImmutableArray<AlphaLayout> packings = Packings(codec, source, _options.Alpha);
            return _options.Alpha switch
            {
                AlphaLayout.Layer when _services.Codecs.CanEncodeAlphaLayer(codec) =>
                [
                    AlphaLayout.Layer,
                    .. packings,
                ],
                AlphaLayout.Layer or AlphaLayout.PackSideBySide or AlphaLayout.PackStacked =>
                    packings,
                _ => [],
            };
        }

        if (_endpoints.VideoSink is null)
        {
            return [];
        }

        return _services.Codecs.CanDecodeAlphaLayer(codec)
            ? [AlphaLayout.Layer, AlphaLayout.PackSideBySide, AlphaLayout.PackStacked]
            : [AlphaLayout.PackSideBySide, AlphaLayout.PackStacked];
    }

    // The packings a sender offers, most preferred first. A packing the options name comes first unless
    // the picture is known not to fit the encoder that way and fits the other. Otherwise the one the
    // picture fits: a landscape picture fits stacked whenever it fits side by side (its doubled height is
    // less than its doubled width), and also where it does not (1440p in H.264: 2560x2880 fits 4096,
    // 5120x1440 does not), so stacked comes first unless the picture is known to be portrait, or only side
    // by side fits.
    private ImmutableArray<AlphaLayout> Packings(
        VideoCodecId codec,
        IVideoSource source,
        AlphaLayout asked
    )
    {
        (VideoSize? known, VideoSize? limit) = Limits(codec, source);
        bool FitsOnly(AlphaLayout way, AlphaLayout other) =>
            known is { } picture
            && limit is { } most
            && Fits(way.PackedSize(picture), most)
            && !Fits(other.PackedSize(picture), most);

        bool sideBySideFirst = asked switch
        {
            AlphaLayout.PackSideBySide => !FitsOnly(
                AlphaLayout.PackStacked,
                AlphaLayout.PackSideBySide
            ),
            AlphaLayout.PackStacked => FitsOnly(
                AlphaLayout.PackSideBySide,
                AlphaLayout.PackStacked
            ),
            _ => (known is { } picture && picture.Height > picture.Width)
                || FitsOnly(AlphaLayout.PackSideBySide, AlphaLayout.PackStacked),
        };
        return sideBySideFirst
            ? [AlphaLayout.PackSideBySide, AlphaLayout.PackStacked]
            : [AlphaLayout.PackStacked, AlphaLayout.PackSideBySide];
    }

    private bool HardwareEncodes(VideoCodecId codec) =>
        _services.Codecs.QueryVideoEncoder(new VideoCodecFormat(codec), device: null)
            is { IsHardwareAccelerated: true };

    // Whether this side's alpha picture packs one way or the other into a codec's encoder; true when it
    // sends no packed alpha, or when the picture's size or the encoder's limits are unknown.
    private bool PacksInto(VideoCodecId codec) =>
        _endpoints.VideoSource is not { } source
        || _options.Alpha
            is not (AlphaLayout.Layer or AlphaLayout.PackSideBySide or AlphaLayout.PackStacked)
        || Limits(codec, source) is not ({ } picture, { } most)
        || Fits(AlphaLayout.PackSideBySide.PackedSize(picture), most)
        || Fits(AlphaLayout.PackStacked.PackedSize(picture), most);

    // The source's picture size and the codec's best encoder's largest picture, where both are known.
    private (VideoSize? Picture, VideoSize? Most) Limits(VideoCodecId codec, IVideoSource source) =>
        (
            source is IVideoInput { Mode: { } mode } ? mode.Size : null,
            _services
                .Codecs.QueryVideoEncoder(new VideoCodecFormat(codec), device: null)
                ?.MaximumSize
        );

    private void OnStateChanged(object? sender, TransportState state)
    {
        LogState(state);
        StateChanged?.Invoke(this, state);
    }

    private void OnCapacity(object? sender, CapacityEstimate estimate)
    {
        long audio = _audioSend is null ? 0 : _audioBitsPerSecond;
        _videoSend?.SetBitrate(
            Math.Min(
                _allocator.VideoBitsPerSecond(
                    estimate.TargetBitsPerSecond,
                    audio,
                    MinimumVideoBitsPerSecond
                ),
                _videoSendLimit
            )
        );
    }

    private void OnKeyframeRequested(object? sender, EventArgs e)
    {
        _services.Metrics.KeyframeRequests.Add(1, StreamTransportMetrics.Direction("received"));
        _videoSend?.RequestKeyframe();
    }

    private void OnCircuitBreaker(object? sender, CircuitBreakerState state)
    {
        LogCircuitBreaker(state);
        CircuitBreakerChanged?.Invoke(this, state);
    }

    private void RequestKeyframe()
    {
        _services.Metrics.KeyframeRequests.Add(1, StreamTransportMetrics.Direction("sent"));
        _transport.RequestKeyframe();
    }

    // Records how the connect ended and closes its span.
    private void OnConnectSettled(Task connected, MediaTime started)
    {
        string outcome;
        if (connected.IsCompletedSuccessfully)
        {
            outcome = "connected";
        }
        else
        {
            outcome = connected.IsCanceled ? "canceled" : "failed";
        }

        _services.Metrics.SessionConnectDuration.Record(
            (_services.Clock.Now - started).TotalSeconds,
            StreamTransportMetrics.Role(_role),
            StreamTransportMetrics.Outcome(outcome)
        );
        if (_connecting is { } activity)
        {
            activity.SetTag("streamtransport.outcome", outcome);
            if (connected.Exception?.InnerException is { } exception)
            {
                activity.AddException(exception);
                activity.SetStatus(ActivityStatusCode.Error, exception.Message);
            }

            activity.Stop();
        }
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

    // What a send transform passes on goes to the packetizer, with the encoded frame's send timing.
    private sealed class TransformedVideo(MediaSession session) : IEncodedVideoConsumer
    {
        public FrameSendTiming? Timing { get; set; }

        public void OnEncoded(in EncodedVideoFrame frame) =>
            _ = session._transport.TrySendVideo(
                in frame,
                session.CaptureTime(frame.Timestamp),
                Timing
            );
    }
}
