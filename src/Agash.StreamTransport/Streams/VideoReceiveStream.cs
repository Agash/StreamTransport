using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Sync;
using Agash.StreamTransport.Threading;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Streams;

/// <summary>
/// Receives one video stream from a peer: the transport hands over complete frames, and a worker
/// decodes, converts what the sink cannot take (and unpacks alpha), and plays each frame on arrival or
/// at its synced slot.
/// </summary>
internal sealed partial class VideoReceiveStream : IVideoFrameConsumer, IAsyncDisposable
{
    // Complete frames waiting for the decoder beyond which it is behind: a decoder or output that cannot
    // keep up drops what waits and resumes at a keyframe, so latency stays bounded instead of growing.
    private const int MaxBacklog = 8;

    // Senders cap at 60 frames a second by default; playout's frame count is reckoned at that rate.
    private const double MaxFrameRate = 60;

    // How long the decoder has to work a backlog off.
    private static readonly TimeSpan _patience = TimeSpan.FromMilliseconds(500);

    private readonly VideoReceiveSetup _setup;
    private readonly IVideoSink _sink;
    private readonly MediaCodecRegistry _registry;
    private readonly Playout _playout;
    private readonly MediaClock _clock;
    private readonly StreamTransportMetrics _metrics;
    private readonly ILogger _logger;
    private readonly ArrivalStamps _stamps;
    private readonly VideoTimingSetup? _timingSetup;

    // Timing frames between arrival and presentation, by the stamp their frame carries; a frame that is
    // skipped or fails takes its entry with it.
    private readonly Lock _timingGate = new();
    private readonly Dictionary<MediaTimestamp, PendingTiming> _timings = [];

    // The orientation of each frame in the decoder that is not upright, by its stamp; bounded like timings.
    private readonly Dictionary<MediaTimestamp, VideoOrientation> _orientations = [];

    private readonly WorkQueue<(
        EncodedFrameBuffer Frame,
        bool Keyframe,
        MediaTimestamp Stamp
    )> _frames = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly Presenter _presenter;
    private IVideoDecoder? _decoder;
    private Transformed? _transformed;
    private int _backlog;
    private int _framesDecoded;
    private int _framesFailed;
    private int _framesSkipped;
    private MediaTime? _behindSince;
    private bool _awaitingKeyframe;
    private int _waiting;

    /// <summary>Initializes a new instance of the <see cref="VideoReceiveStream"/> class: starts the decode worker.</summary>
    /// <param name="setup">The negotiated format and keyframe request.</param>
    /// <param name="sink">Where frames go.</param>
    /// <param name="registry">Where the decoder and processors come from.</param>
    /// <param name="playout">The session's playout.</param>
    /// <param name="clock">The local media clock.</param>
    /// <param name="metrics">The library's instruments.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timing">Where timing frames go; none traced when null.</param>
    public VideoReceiveStream(
        VideoReceiveSetup setup,
        IVideoSink sink,
        MediaCodecRegistry registry,
        Playout playout,
        MediaClock clock,
        StreamTransportMetrics metrics,
        ILogger logger,
        VideoTimingSetup? timing = null
    )
    {
        _setup = setup;
        _timingSetup = timing;
        _sink = sink;
        _registry = registry;
        _playout = playout;
        _metrics = metrics;
        _clock = clock;
        _logger = logger;
        _stamps = new ArrivalStamps(clock);
        _presenter = new Presenter(this);
        _worker = Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>Gets frames decoded.</summary>
    public int FramesDecoded => Volatile.Read(ref _framesDecoded);

    /// <summary>Gets the number of frames the decoder rejected, usually for a loss inside them that was not repaired.</summary>
    public int FramesFailed => Volatile.Read(ref _framesFailed);

    /// <summary>Gets frames dropped undecoded because the decoder or the output fell behind.</summary>
    public int FramesSkipped => Volatile.Read(ref _framesSkipped);

    // The frames playout keeps while they wait for their slots, at most: its longest wait at the highest
    // frame rate sent, and the one being shown.
    private int HeldFrames => (int)Math.Ceiling(_playout.MaxDelay.TotalSeconds * MaxFrameRate) + 1;

    /// <summary>Takes a complete frame from the transport, on its receive thread; the stream owns it.</summary>
    /// <param name="frame">The access unit.</param>
    /// <param name="keyframe">Whether it can be decoded on its own.</param>
    /// <param name="capture">When the sender captured it, when known.</param>
    /// <param name="timing">The frame's timing, when the sender timed it.</param>
    /// <param name="orientation">How to turn the decoded picture upright.</param>
    public void OnEncodedFrame(
        EncodedFrameBuffer frame,
        bool keyframe,
        NtpTime? capture,
        VideoReceiveTiming? timing = null,
        VideoOrientation orientation = default
    )
    {
        MediaTimestamp stamp = _stamps.Stamp(capture);
        if (orientation != default)
        {
            lock (_timingGate)
            {
                if (_orientations.Count > 64)
                {
                    _orientations.Clear();
                }

                _orientations[stamp] = orientation;
            }
        }

        if (timing is { } received && capture is { } captured && _timingSetup is not null)
        {
            lock (_timingGate)
            {
                // Bounded: a frame that never presents (dropped, failed) leaves an entry behind.
                if (_timings.Count > 64)
                {
                    _timings.Clear();
                }

                _timings[stamp] = new PendingTiming(received, captured);
            }
        }

        if (_frames.TryWrite((frame, keyframe, stamp)))
        {
            Interlocked.Increment(ref _waiting);
        }
        else
        {
            frame.Dispose();
        }
    }

    /// <summary>
    /// A decoded frame goes to playout as decoded; it is converted for the sink when it is shown, straight
    /// into the sink's own surface where the sink lends one, so nothing is converted that is not shown.
    /// </summary>
    /// <param name="frame">The decoded frame.</param>
    public void OnFrame(in VideoFrame frame)
    {
        Interlocked.Increment(ref _framesDecoded);
        _metrics.VideoFramesDecoded.Add(1, StreamTransportMetrics.Codec(_setup.Format.Codec));
        VideoFrame shown = frame;
        lock (_timingGate)
        {
            if (
                _orientations.Count > 0
                && _orientations.Remove(frame.Timestamp, out VideoOrientation orientation)
            )
            {
                shown = frame.WithOrientation(orientation);
            }
        }

        Action? presented = null;
        if (_timingSetup is { } setup)
        {
            lock (_timingGate)
            {
                if (_timings.Remove(frame.Timestamp, out PendingTiming pending))
                {
                    // A hardware decoder hands the frame over after Decode returns, so decoding ends here.
                    pending.DecodeFinish = WallNow();
                    presented = Presented(setup, pending);
                }
            }
        }

        _playout.Video(in shown, _stamps.TakeCapture(shown.Timestamp), _presenter, presented);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _frames.Complete();
        await _stop.CancelAsync().ConfigureAwait(false);
        await _worker.ConfigureAwait(false);
        while (_frames.TryRead(out (EncodedFrameBuffer Frame, bool, MediaTimestamp) left))
        {
            left.Frame.Dispose();
        }

        _presenter.Dispose();
        _decoder?.Dispose();
        _stop.Dispose();
    }

    // In a method of its own, so only a frame with a timing report pays for its closure.
    private Action Presented(VideoTimingSetup setup, PendingTiming pending) =>
        () => Report(setup, pending);

    private void Report(VideoTimingSetup setup, PendingTiming pending)
    {
        NtpTime now = WallNow();
        VideoReceiveTiming t = pending.Received;
        setup.Reported(
            new VideoFrameTimingReport(
                t.Reasons,
                pending.Capture,
                t.EncodeStart,
                t.EncodeFinish,
                t.PacketizationFinish,
                t.PacerExit,
                t.FirstPacketReceived,
                t.LastPacketReceived,
                pending.DecodeStart,
                pending.DecodeFinish,
                now,
                setup.SenderClockOffset()
            )
        );
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!_frames.IsFinished)
            {
                if (
                    !_frames.TryRead(
                        out (EncodedFrameBuffer Frame, bool Keyframe, MediaTimestamp Stamp) next
                    )
                )
                {
                    _ = await _frames.WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                (EncodedFrameBuffer frame, bool keyframe, MediaTimestamp stamp) = next;
                int waiting = Interlocked.Decrement(ref _waiting);
                using (frame)
                {
                    // A transform sees every frame the depacketizer completes, as the W3C WebRTC Encoded
                    // Transform places it (section 2); what it passes on is then decoded or skipped.
                    EncodedVideoFrame encoded = new(
                        frame.Span,
                        _setup.Format.Codec,
                        keyframe,
                        stamp
                    );
                    if (_setup.Transform is { } transform)
                    {
                        _backlog = waiting;
                        _transformed ??= new Transformed(this);
                        transform.Transform(in encoded, _transformed);
                    }
                    else
                    {
                        Admit(in encoded, waiting);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: cancellation is how the stream stops.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogWorkerFailed(exception);
        }
    }

    // Drops this frame and every one waiting, and resumes at the next keyframe, asking for one now.
    private void CatchUp(MediaTimestamp stamp, int backlog)
    {
        Skip(stamp);
        while (
            _frames.TryRead(
                out (EncodedFrameBuffer Frame, bool Keyframe, MediaTimestamp Stamp) waiting
            )
        )
        {
            Interlocked.Decrement(ref _waiting);
            waiting.Frame.Dispose();
            Skip(waiting.Stamp);
        }

        _awaitingKeyframe = true;
        LogBehind(backlog + 1);
        RequestKeyframe();
    }

    private void Skip(MediaTimestamp stamp)
    {
        Interlocked.Increment(ref _framesSkipped);
        _metrics.VideoFramesSkipped.Add(1, StreamTransportMetrics.Codec(_setup.Format.Codec));
        _ = _stamps.TakeCapture(stamp);
    }

    // Decodes a frame, or skips it: until the keyframe a lost frame needs, and with everything waiting
    // once the decoder is too far behind.
    private void Admit(in EncodedVideoFrame frame, int waiting)
    {
        if (_awaitingKeyframe && !frame.Keyframe)
        {
            Skip(frame.Timestamp);
            return;
        }

        // Many frames waiting at once say nothing of the decoder's speed: they come together after a stall of the
        // network, and while the decoder opens. It is too slow when it does not work them off.
        _awaitingKeyframe = false;
        if (_decoder is null || waiting < MaxBacklog)
        {
            _behindSince = null;
        }
        else if (_clock.Now - (_behindSince ??= _clock.Now) >= _patience)
        {
            _behindSince = null;
            CatchUp(frame.Timestamp, waiting);
            return;
        }

        Decode(in frame);
    }

    private void Decode(in EncodedVideoFrame frame)
    {
        MediaTimestamp stamp = frame.Timestamp;
        try
        {
            _decoder ??= CreateDecoder();
            MediaTime started = _clock.Now;
            NoteDecodeStart(stamp);
            _decoder.Decode(in frame, this);
            _metrics.VideoDecodeDuration.Record(
                (_clock.Now - started).TotalSeconds,
                StreamTransportMetrics.Codec(_setup.Format.Codec)
            );
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A frame the decoder rejects loses the picture until the next keyframe, so one is asked for.
            Interlocked.Increment(ref _framesFailed);
            _metrics.VideoFramesFailed.Add(1, StreamTransportMetrics.Codec(_setup.Format.Codec));
            LogDecodeFailed(exception);
            _ = _stamps.TakeCapture(stamp);
            RequestKeyframe();
        }
    }

    // The wall clock, read directly as the transport reads it for packet arrivals, so every receive-side
    // stamp of a timing frame is on one clock: an anchored mapping drifts from it by milliseconds.
    private NtpTime WallNow() => NtpTime.From(_clock.TimeProvider.GetUtcNow());

    // The decode start of a timing frame; decoding ends when the decoder hands the frame over (OnFrame),
    // which a hardware decoder does after Decode returns.
    private void NoteDecodeStart(MediaTimestamp stamp)
    {
        if (_timingSetup is null)
        {
            return;
        }

        lock (_timingGate)
        {
            if (_timings.TryGetValue(stamp, out PendingTiming pending))
            {
                pending.DecodeStart = WallNow();
                _timings[stamp] = pending;
            }
        }
    }

    private bool NeedsProcessing(
        VideoStreamDescription description,
        VideoConstraints constraints
    ) =>
        _setup.Alpha.IsPacked()
        || !constraints.Storages.Contains(description.Storage)
        || !constraints.PixelFormats.Contains(description.PixelFormat)
        || (constraints.Device is { } device && description.Device != device)
        || constraints.Fit(description.Size) != description.Size;

    private bool TakesColourAlone(in VideoFrame frame, VideoConstraints constraints) =>
        _setup.Alpha.IsPacked()
        && frame.Storage.Kind == VideoStorageKind.Cpu
        && frame.Format.PixelFormat is PixelFormat.Nv12 or PixelFormat.I420
        && (
            _setup.Alpha == AlphaLayout.PackStacked
                ? frame.Format.VisibleRect.Height % 4 == 0
                : frame.Format.VisibleRect.Width % 4 == 0
        )
        && constraints.Storages.Contains(VideoStorageKind.Cpu)
        && constraints.PixelFormats.Contains(frame.Format.PixelFormat)
        && !constraints.PixelFormats.Any(static f => f.HasAlpha())
        && constraints.Canvas is null;

    private IVideoProcessor CreateProcessor(
        VideoStreamDescription description,
        VideoConstraints constraints
    )
    {
        AlphaLayout alpha = _setup.Alpha.Unpacking();
        VideoSize picture = alpha.ColourSize(description.Size);
        VideoSize wanted = constraints.Fit(picture);
        return _registry.TryCreateVideoProcessor(
            description,
            new VideoProcessing(constraints, Size: wanted == picture ? null : wanted, Alpha: alpha),
            out IVideoProcessor? processor
        )
            ? processor
            : throw new InvalidOperationException(
                $"No registered processor turns decoded {description} into what the sink takes."
            );
    }

    // The decoder writes what the sink takes when it can. A GPU sink that takes RGB (Spout, Syphon) gets
    // the decoder's own format on its storage and GPU instead, which a processor converts there; only
    // when no decoder reaches the sink's storage does decoding fall back to system memory.
    private IVideoDecoder CreateDecoder()
    {
        // An alpha layer is decoded into frames with alpha, in memory: no hardware decoder keeps it.
        if (_setup.Alpha == AlphaLayout.Layer)
        {
            return _registry.TryCreateVideoDecoder(
                _setup.Format,
                VideoConstraints.Cpu(PixelFormat.Yuva420),
                out IVideoDecoder? layered,
                AlphaLayout.Layer
            )
                ? layered
                : throw new InvalidOperationException(
                    $"No registered decoder decodes the alpha layer of {_setup.Format.Codec}."
                );
        }

        VideoConstraints sink = _sink.Constraints with { HeldFrames = HeldFrames };
        ImmutableArray<PixelFormat> any = [.. Enum.GetValues<PixelFormat>()];

        // A packed frame is unpacked from the decoder's own 4:2:0: converted to the sink's RGB first, its
        // alpha half would be colour.
        VideoConstraints[] outputs;
        if (_setup.Alpha.IsPacked())
        {
            outputs =
            [
                .. UnpackedOnTheGpu(sink),
                sink with
                {
                    PixelFormats = [PixelFormat.Nv12, PixelFormat.I420],
                },
                VideoConstraints.Cpu(PixelFormat.Nv12, PixelFormat.I420) with
                {
                    HeldFrames = HeldFrames,
                },
            ];
        }
        else
        {
            outputs =
            [
                sink,
                sink with
                {
                    PixelFormats = any,
                },
                VideoConstraints.Cpu(any) with
                {
                    HeldFrames = HeldFrames,
                },
            ];
        }

        foreach (VideoConstraints output in outputs)
        {
            if (_registry.TryCreateVideoDecoder(_setup.Format, output, out IVideoDecoder? decoder))
            {
                return decoder;
            }
        }

        throw new InvalidOperationException(
            $"No registered decoder opened for {_setup.Format.Codec}."
        );
    }

    // A sink in memory that takes alpha gets frames a GPU unpacked and read back in one go, where a processor
    // does that for a storage: a packed frame is twice the picture, and unpacking it on the CPU takes longer
    // than a frame lasts at 1080p and 60 fps.
    private IEnumerable<VideoConstraints> UnpackedOnTheGpu(VideoConstraints sink)
    {
        if (
            !sink.Storages.All(static s => s == VideoStorageKind.Cpu)
            || !sink.PixelFormats.Any(static f => f is PixelFormat.Bgra or PixelFormat.Rgba)
        )
        {
            yield break;
        }

        // Any size will do: what a processor takes does not depend on it.
        VideoSize size = new(256, 256);
        VideoProcessing unpacking = new(sink, Alpha: _setup.Alpha.Unpacking());
        foreach (VideoStorageKind storage in Enum.GetValues<VideoStorageKind>())
        {
            if (
                storage != VideoStorageKind.Cpu
                && _registry.QueryVideoProcessor(
                    new VideoStreamDescription(storage, PixelFormat.Nv12, size),
                    unpacking
                )
                    is not null
            )
            {
                yield return sink with
                {
                    Storages = [storage],
                    PixelFormats = [PixelFormat.Nv12],
                };
            }
        }
    }

    // Asks for a keyframe unless one was asked for within the interval; true when it asked.
    private void RequestKeyframe()
    {
        _setup.RequestKeyframe();
        LogKeyframeRequested();
    }

    [LoggerMessage(
        2072,
        LogLevel.Error,
        "The video decode worker stopped; no more video is played."
    )]
    private partial void LogWorkerFailed(Exception exception);

    [LoggerMessage(
        2071,
        LogLevel.Warning,
        "Video decoding fell {Frames} frames behind; they are dropped and decoding resumes at the next keyframe."
    )]
    private partial void LogBehind(int frames);

    [LoggerMessage(2050, LogLevel.Debug, "A video frame failed to decode; asking for a keyframe.")]
    private partial void LogDecodeFailed(Exception exception);

    [LoggerMessage(2051, LogLevel.Debug, "Asked the sender for a keyframe.")]
    private partial void LogKeyframeRequested();

    // A timing frame's stamps so far: what arrived with it, then its decoding.
    [StructLayout(LayoutKind.Auto)]
    private struct PendingTiming(VideoReceiveTiming received, NtpTime capture)
    {
        public VideoReceiveTiming Received { get; } = received;

        public NtpTime Capture { get; } = capture;

        public NtpTime DecodeStart { get; set; }

        public NtpTime DecodeFinish { get; set; }
    }

    // A frame and the processor that draws it, for a sink that lends its surface.
    private readonly ref struct Drawing(IVideoProcessor processor, VideoFrame frame)
    {
        public readonly IVideoProcessor Processor = processor;

        public readonly VideoFrame Frame = frame;
    }

    // What a receive transform passes on is admitted as the frame it came from would have been.
    private sealed class Transformed(VideoReceiveStream stream) : IEncodedVideoConsumer
    {
        public void OnEncoded(in EncodedVideoFrame frame) =>
            stream.Admit(in frame, stream._backlog);
    }

    // Shows frames as playout releases them: as they are when the sink takes them, otherwise converted,
    // drawn straight into the surface the sink lends when it lends one, else through the processor's own
    // surfaces. A frame the sink skips, its surfaces all in use, is not converted. Playout releases from its scheduler or, for a frame without a capture time, from the
    // decode worker, so showing is serialised.
    private sealed class Presenter(VideoReceiveStream stream) : IVideoFrameConsumer, IDisposable
    {
        private readonly Lock _gate = new();
        private IVideoProcessor? _processor;
        private VideoStreamDescription? _described;
        private VideoConstraints? _planned;
        private bool _disposed;

        public void OnFrame(in VideoFrame frame)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                VideoConstraints constraints = stream._sink.Constraints;

                // A side-by-side frame for a sink that takes no alpha: its colour is the left half, in
                // the decoder's own format, so the sink gets that half as it is, with nothing unpacked
                // or converted for an alpha it would drop.
                if (stream.TakesColourAlone(in frame, constraints))
                {
                    stream._sink.OnFrame(
                        stream._setup.Alpha == AlphaLayout.PackStacked
                            ? frame.TopOf(frame.Format.VisibleRect.Height / 2)
                            : frame.LeftOf(frame.Format.VisibleRect.Width / 2)
                    );
                    return;
                }

                VideoStreamDescription description = new(
                    frame.Storage.Kind,
                    frame.Format.PixelFormat,
                    new VideoSize(frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height),
                    frame.Storage.Device
                );
                if (description != _described || !ReferenceEquals(constraints, _planned))
                {
                    _processor?.Dispose();
                    _processor = stream.NeedsProcessing(description, constraints)
                        ? stream.CreateProcessor(description, constraints)
                        : null;
                    _described = description;
                    _planned = constraints;
                }

                if (_processor is not { } processor)
                {
                    stream._sink.OnFrame(in frame);
                    return;
                }

                VideoStreamDescription output = processor.Info.Output;
                VideoFormat drawn = new(output.PixelFormat, output.Size.Width, output.Size.Height);
                VideoRenderResult result = stream._sink.Render(
                    drawn,
                    new Drawing(processor, frame),
                    static (in target, scoped in drawing) =>
                        drawing.Processor.TryProcess(in drawing.Frame, in target)
                );
                if (result == VideoRenderResult.Unavailable)
                {
                    processor.Process(in frame, stream._sink);
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _processor?.Dispose();
                _processor = null;
            }
        }
    }
}
