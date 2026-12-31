using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Streams;
using Agash.StreamTransport.Sync;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Sessions;

/// <summary>
/// What a session sends: a stream for each source, whose encoded frames go to the transport with their capture times.
/// The transport's capacity, less what audio and loss recovery take, is the video encoder's target.
/// </summary>
/// <param name="endpoints">The session's sources.</param>
/// <param name="options">The session's options.</param>
/// <param name="services">What the host's sessions share.</param>
/// <param name="transport">The transport.</param>
/// <param name="logger">The session's logger.</param>
internal sealed class SessionSender(
    MediaEndpoints endpoints,
    MediaSessionOptions options,
    SessionServices services,
    IMediaTransport transport,
    ILogger logger
) : IAsyncDisposable
{
    private const long DefaultStartBitsPerSecond = 2_000_000;
    private const long MinimumVideoBitsPerSecond = 100_000;

    private readonly CaptureClock _captureClock = new(services.Clock);
    private readonly MediaRateAllocator _allocator = new(
        transport.SentBytes,
        services.Clock.TimeProvider
    );
    private VideoSendStream? _video;
    private AudioSendStream? _audio;
    private TransformedVideo? _transformed;
    private int _audioBitsPerSecond;

    // The most video the peer takes (RFC 9429 section 5.10), or no limit.
    private long _videoLimit = long.MaxValue;

    /// <summary>Gets the video frames sent.</summary>
    public int VideoFramesSent => _video?.FramesSent ?? 0;

    /// <summary>Gets the video frames dropped before they were encoded.</summary>
    public int VideoFramesDropped => _video?.FramesDropped ?? 0;

    /// <summary>Gets the audio frames sent.</summary>
    public int AudioFramesSent => _audio?.FramesSent ?? 0;

    /// <summary>Starts sending the video source, when there is one.</summary>
    /// <param name="video">What was agreed.</param>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The sender keeps the stream and disposes it when the session closes."
    )]
    public void Start(NegotiatedVideo video)
    {
        if (endpoints.VideoSource is not { } source)
        {
            return;
        }

        _videoLimit = video.SendLimitBitsPerSecond ?? long.MaxValue;
        long start = Math.Min(transport.Capacity.TargetBitsPerSecond, _videoLimit);

        // The stream is encoded for what the receiver declared it decodes: its profile and level.
        _video = new VideoSendStream(
            source,
            new VideoSendSetup(
                video.Encode,
                start > 0 ? start : Math.Min(DefaultStartBitsPerSecond, _videoLimit),
                video.Alpha
            ),
            services.Codecs,
            options,
            Send,
            services.Clock,
            services.Metrics,
            logger
        );
    }

    /// <summary>Starts sending the audio source, when there is one.</summary>
    /// <param name="audio">What was agreed.</param>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The sender keeps the stream and disposes it when the session closes."
    )]
    public void Start(NegotiatedAudio audio)
    {
        if (endpoints.AudioSource is not { } source)
        {
            return;
        }

        // The peer's limit lowers the encoder's rate (RFC 9429 section 5.10).
        _audioBitsPerSecond = (int)
            Math.Min(options.AudioBitsPerSecond, audio.SendLimitBitsPerSecond ?? long.MaxValue);
        _audio = new AudioSendStream(
            source,
            audio.Format,
            services.Codecs,
            options with
            {
                AudioBitsPerSecond = _audioBitsPerSecond,
            },
            Send,
            services.Metrics
        );
    }

    /// <summary>Gives the video what the path carries beside the audio and the repairs.</summary>
    /// <param name="capacity">What the path carries.</param>
    public void Adapt(CapacityEstimate capacity)
    {
        if (capacity.TargetBitsPerSecond == 0)
        {
            _video?.SetBitrate(0);
            return;
        }

        long audio = _audio is null ? 0 : _audioBitsPerSecond;
        _video?.SetBitrate(
            Math.Min(
                _allocator.VideoBitsPerSecond(
                    capacity.TargetBitsPerSecond,
                    audio,
                    MinimumVideoBitsPerSecond
                ),
                _videoLimit
            )
        );
    }

    /// <summary>Makes the next video frame a keyframe.</summary>
    public void RequestKeyframe() => _video?.RequestKeyframe();

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_video is not null)
        {
            await _video.DisposeAsync().ConfigureAwait(false);
        }

        _audio?.Dispose();
    }

    private void Send(in EncodedVideoFrame frame, FrameSendTiming? timing)
    {
        if (endpoints.VideoSendTransform is { } transform)
        {
            _transformed ??= new TransformedVideo(this);
            _transformed.Timing = timing;
            transform.Transform(in frame, _transformed);
        }
        else
        {
            Pass(in frame, timing);
        }
    }

    private void Pass(in EncodedVideoFrame frame, FrameSendTiming? timing) =>
        _ = transport.TrySendVideo(in frame, CaptureTime(frame.Timestamp), timing);

    private void Send(in EncodedAudioFrame frame) =>
        _ = transport.TrySendAudio(in frame, CaptureTime(frame.Timestamp));

    // Only a capture time travels as one: abs-capture-time has no way to say a time was merely observed,
    // and a receiver lip-syncing on an observation would trust it as much as a capture.
    private NtpTime? CaptureTime(MediaTimestamp timestamp) =>
        timestamp.Kind == TimestampKind.Capture ? _captureClock.ToNtp(timestamp.Origin) : null;

    // What a send transform passes on goes to the packetizer, with the encoded frame's send timing.
    private sealed class TransformedVideo(SessionSender sender) : IEncodedVideoConsumer
    {
        public FrameSendTiming? Timing { get; set; }

        public void OnEncoded(in EncodedVideoFrame frame) => sender.Pass(in frame, Timing);
    }
}
