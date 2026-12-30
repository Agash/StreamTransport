using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Streams;
using Agash.StreamTransport.Sync;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Sessions;

/// <summary>
/// What a session receives: a stream for each sink, played out together. Frames that arrive before their stream is
/// there are let go.
/// </summary>
internal sealed class SessionReceiver : IReceivedMediaConsumer, IAsyncDisposable
{
    private static readonly TimeSpan _outputLatencyInterval = TimeSpan.FromSeconds(1);

    private readonly MediaEndpoints _endpoints;
    private readonly MediaSessionOptions _options;
    private readonly SessionServices _services;
    private readonly IMediaTransport _transport;
    private readonly ILogger _logger;
    private readonly ITimer? _outputLatency;

    // The video's playout: the session's, unless the peer's audio and video are not played together.
    private Playout? _videoPlayout;
    private VideoReceiveStream? _video;
    private AudioReceiveStream? _audio;

    /// <summary>Initializes a new instance of the <see cref="SessionReceiver"/> class.</summary>
    /// <param name="endpoints">The session's sinks.</param>
    /// <param name="options">The session's options.</param>
    /// <param name="services">What the host's sessions share.</param>
    /// <param name="transport">The transport.</param>
    /// <param name="logger">The session's logger.</param>
    public SessionReceiver(
        MediaEndpoints endpoints,
        MediaSessionOptions options,
        SessionServices services,
        IMediaTransport transport,
        ILogger logger
    )
    {
        _endpoints = endpoints;
        _options = options;
        _services = services;
        _transport = transport;
        _logger = logger;
        Playout = new Playout(options, services.Clock, logger, services.Metrics);
        if (endpoints.AudioSink is not null || endpoints.VideoSink is not null)
        {
            // ! The state is the object the callback was registered with.
            _outputLatency = services.Clock.TimeProvider.CreateTimer(
                static state => ((SessionReceiver)state!).ApplyOutputOffset(),
                this,
                TimeSpan.Zero,
                _outputLatencyInterval
            );
        }
    }

    /// <summary>Raised with the level of each audio packet that carries one.</summary>
    public event EventHandler<AudioLevel>? AudioLevelReceived;

    /// <summary>Raised with each timing frame's report.</summary>
    public event EventHandler<VideoFrameTimingReport>? VideoFrameTimed;

    /// <summary>Gets the playout's state and counts.</summary>
    public Playout Playout { get; }

    /// <summary>Gets the video stream, once there is one.</summary>
    public VideoReceiveStream? Video => Volatile.Read(ref _video);

    /// <summary>Gets the audio stream, once there is one.</summary>
    public AudioReceiveStream? Audio => Volatile.Read(ref _audio);

    /// <summary>Gets or sets how much later audio plays than video, instead of what the sinks report.</summary>
    public TimeSpan? AudioOutputOffset
    {
        get;
        set
        {
            field = value;
            ApplyOutputOffset();
        }
    }

    /// <summary>Plays the video on its own from here on, before its stream starts.</summary>
    public void SeparateVideo() =>
        _videoPlayout = new Playout(_options, _services.Clock, _logger, _services.Metrics);

    /// <summary>Starts receiving video, when there is a sink.</summary>
    /// <param name="video">What was agreed.</param>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The receiver keeps the stream and disposes it when the session closes."
    )]
    public void Start(NegotiatedVideo video)
    {
        if (_endpoints.VideoSink is not { } sink)
        {
            return;
        }

        Volatile.Write(
            ref _video,
            new VideoReceiveStream(
                new VideoReceiveSetup(
                    video.Decode,
                    video.Alpha,
                    RequestKeyframe,
                    _endpoints.VideoReceiveTransform
                ),
                sink,
                _services.Codecs,
                _videoPlayout ?? Playout,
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

    /// <summary>Starts receiving audio, when there is a sink.</summary>
    /// <param name="audio">What was agreed.</param>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The receiver keeps the stream and disposes it when the session closes."
    )]
    public void Start(NegotiatedAudio audio)
    {
        if (_endpoints.AudioSink is not { } sink)
        {
            return;
        }

        Volatile.Write(
            ref _audio,
            new AudioReceiveStream(
                audio.Format,
                sink,
                _services.Codecs,
                Playout,
                _services.Clock,
                _services.Metrics,
                _logger
            )
        );
    }

    /// <inheritdoc/>
    public void OnVideoFrame(
        EncodedFrameBuffer frame,
        bool keyframe,
        NtpTime? capture,
        VideoReceiveTiming? timing,
        VideoOrientation orientation
    )
    {
        if (Video is { } stream)
        {
            stream.OnEncodedFrame(frame, keyframe, capture, timing, orientation);
        }
        else
        {
            frame.Dispose();
        }
    }

    /// <inheritdoc/>
    public void OnPlayoutDelayRequested(PlayoutDelayRange range) => Playout.Request(range);

    /// <inheritdoc/>
    public void OnAudioPacket(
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

        if (Audio is { } stream)
        {
            stream.OnPacket(packet, sequence, position, capture);
        }
        else
        {
            packet.Dispose();
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_outputLatency is not null)
        {
            await _outputLatency.DisposeAsync().ConfigureAwait(false);
        }

        if (_video is not null)
        {
            await _video.DisposeAsync().ConfigureAwait(false);
        }

        if (_audio is not null)
        {
            await _audio.DisposeAsync().ConfigureAwait(false);
        }

        await Playout.DisposeAsync().ConfigureAwait(false);
        if (_videoPlayout is not null)
        {
            await _videoPlayout.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The offset the playout uses: the application's, or the video sink's output latency less the audio
    // sink's. Sinks report theirs once running and as their buffers change, so it is read again every
    // second; a change under a millisecond is left alone, so playout does not jitter with the sinks'
    // buffer levels.
    private void ApplyOutputOffset()
    {
        TimeSpan offset = AudioOutputOffset
            ?? (
                (_endpoints.VideoSink?.OutputLatency ?? TimeSpan.Zero)
                - (_endpoints.AudioSink?.OutputLatency ?? TimeSpan.Zero)
            );
        if ((offset - Playout.AudioOutputOffset).Duration() >= TimeSpan.FromMilliseconds(1))
        {
            Playout.AudioOutputOffset = offset;
        }
    }

    private void OnVideoFrameTimed(VideoFrameTimingReport report)
    {
        _services.Metrics.RecordTiming(report);
        VideoFrameTimed?.Invoke(this, report);
    }

    private void RequestKeyframe()
    {
        _services.Metrics.KeyframeRequests.Add(1, StreamTransportMetrics.Direction("sent"));
        _transport.RequestKeyframe();
    }
}
