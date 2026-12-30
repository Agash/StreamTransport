using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// One FFmpeg encoder for every backend. It opens on the first frame, when the frame's storage and device are known, with
/// the input for that storage; later frames must come the same way. A rate change the encoder cannot take while running
/// reopens it with a keyframe, so congestion control reaches every backend.
/// </summary>
internal sealed partial class FFmpegVideoEncoder : IVideoEncoder
{
    private readonly EncoderSetup _setup;
    private readonly ILogger _logger;
    private readonly EncoderInputs _inputs;
    private readonly EncoderOpener _opener;
    private readonly StandbyEncoder _standby;
    private readonly ReopenPolicy _policy;
    private readonly Lock _gate = new();

    // The rate wanted, apart from the configuration: congestion control moves it every few feedback reports, and a
    // copied configuration each time would be garbage.
    private RateTarget _target;

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "Close disposes it, which every ending goes through."
    )]
    private EncoderSession? _session;
    private bool _keyframePending;
    private long _lastPts = long.MinValue;

    // When the encoder last refused a frame of an alpha layer.
    private long? _refusedAt;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="FFmpegVideoEncoder"/> class.</summary>
    /// <param name="setup">What it is opened as.</param>
    /// <param name="logger">Logging.</param>
    /// <param name="metrics">The instruments; none for a probe.</param>
    /// <param name="time">The clock.</param>
    public FFmpegVideoEncoder(
        EncoderSetup setup,
        ILogger logger,
        FFmpegCodecMetrics? metrics,
        TimeProvider time
    )
    {
        _setup = setup;
        _logger = logger;
        _target = setup.Configuration.Rate;
        _inputs = new EncoderInputs(setup, logger);
        _opener = new EncoderOpener(setup, logger, metrics, time);
        _standby = new StandbyEncoder(_opener, setup.Info.ImplementationName, logger);
        _policy = new ReopenPolicy(time);
    }

    /// <inheritdoc/>
    public VideoEncoderInfo Info => _setup.Info;

    /// <inheritdoc/>
    public void Encode(
        in VideoFrame frame,
        in EncodeRequest request,
        IEncodedVideoConsumer consumer
    )
    {
        ArgumentNullException.ThrowIfNull(consumer);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfNotTaken(in frame);
            if (_session is { } running && running.Storage != frame.Storage.Kind)
            {
                // Another storage needs another input: everything is opened again.
                Drain(running, consumer);
                Close();
                _session = Open(in frame, "storage");
            }

            EncoderSession session = _session ??= Open(in frame, "start");
            GoOnWithNext(session, request.Keyframe, consumer);

            long pts = Math.Max(CodecTime.ToPts(frame.Timestamp.Time), _lastPts + 1);
            session.Prepare(in frame, pts, request.Keyframe || _keyframePending);
            _lastPts = pts;
            _keyframePending = false;
            Follow(session, pts);
            FollowCeiling(session, pts);
            EncodePrepared(session, pts, consumer);
        }
    }

    /// <inheritdoc/>
    public void Reconfigure(in RateTarget target)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(target.BitsPerSecond);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _target = target;
            if (_session is { } session)
            {
                _policy.OnTarget(session.Held.BitsPerSecond, target.BitsPerSecond);
                ReopenIfWorthIt(session);
            }
        }
    }

    /// <inheritdoc/>
    public void Flush(IEncodedVideoConsumer consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is { } session)
            {
                // An encoder that has seen end of stream takes no more frames; the next frame opens a new one.
                Drain(session, consumer);
                Close();
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _disposed = true;
                Close();
                _standby.Dispose();
            }
        }
    }

    /// <summary>Changes the rate of the running encoder, without reopening it.</summary>
    /// <param name="bitsPerSecond">The rate.</param>
    /// <returns>False when the encoder, or its driver, takes a rate only when opened.</returns>
    internal bool TryRetarget(long bitsPerSecond)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _session is { } session && TryRetarget(session, bitsPerSecond);
        }
    }

    /// <summary>For tests: the encoder being opened alongside is ready, so the next frame goes to it.</summary>
    internal void WaitForPrepared() => _standby.Wait();

    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Debug,
        Message = "{Encoder} retargeted to {BitsPerSecond} b/s while running"
    )]
    private static partial void LogRateChanged(ILogger logger, string encoder, long bitsPerSecond);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Debug,
        Message = "{Encoder} takes a new {Reason} only when opened; opening the next one at {BitsPerSecond} b/s"
    )]
    private static partial void LogReopening(
        ILogger logger,
        string encoder,
        string reason,
        long bitsPerSecond
    );

    [LoggerMessage(
        EventId = 1005,
        Level = LogLevel.Information,
        Message = "{Encoder} refused a frame under {Ceiling} b/s; it goes on under {Raised} b/s"
    )]
    private static partial void LogCeilingRaised(
        ILogger logger,
        Exception exception,
        string encoder,
        long ceiling,
        long raised
    );

    private void ThrowIfNotTaken(in VideoFrame frame)
    {
        if (!Info.Input.Accepts(frame.Storage, frame.Format.PixelFormat))
        {
            throw new ArgumentException(
                $"{Info.ImplementationName} does not take {frame.Storage.Kind} {frame.Format.PixelFormat} frames.",
                nameof(frame)
            );
        }

        VideoSize visible = new(frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height);
        VideoSize size = _setup.Configuration.Size;
        if (visible != size)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The frame is {visible.Width}x{visible.Height}; the encoder was configured for {size.Width}x{size.Height}."
                ),
                nameof(frame)
            );
        }
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The session returned owns the encoder and its input."
    )]
    private EncoderSession Open(in VideoFrame frame, string reason)
    {
        EncoderInput input = _inputs.For(in frame);
        try
        {
            VideoColor color = _opener.SignalledColor(frame.Color);
            VideoStorageKind storage = frame.Storage.Kind;
            return new EncoderSession(
                _opener.Open(input, storage, _target, color, reason),
                input,
                storage,
                color
            );
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    // Before a frame: the encoder opened alongside takes over once it is ready. An encoder that ignores a forced
    // picture type starts a new one for a keyframe, as a new encoder's first frame is always an IDR; that one, and one
    // that failed to open alongside, is opened here, where a failure reaches the caller.
    private void GoOnWithNext(EncoderSession session, bool keyframe, IEncodedVideoConsumer consumer)
    {
        bool byReopen = keyframe && !_setup.ForcesKeyframes && session.HasStarted;
        if (byReopen)
        {
            // One being opened alongside starts with the keyframe asked for.
            _standby.Wait();
        }

        string reason = _standby.Reason ?? "keyframe";
        if (!_standby.TryTake(out OpenedEncoder? next) && !byReopen)
        {
            return;
        }

        Drain(session, consumer);
        session.Replace(
            next ?? _opener.Open(session.Input, session.Storage, _target, session.Color, reason)
        );
        _policy.OnTarget(session.Held.BitsPerSecond, _target.BitsPerSecond);
        _keyframePending = true;
    }

    // Before a frame. An encoder that takes a rate at no cost is given it with the frame; a driver that refuses it after
    // all is treated as any encoder that takes a rate only when opened.
    private void Follow(EncoderSession session, long pts)
    {
        if (Info.RateChange != RateChange.InPlace)
        {
            ReopenIfWorthIt(session);
        }
        else if (
            session.Rate.Next(CodecTime.ToTimeSpan(pts), _target.BitsPerSecond) is { } rate
            && !TryRetarget(session, rate)
            && IsWorthReopening(session)
        )
        {
            Reopen(session, "rate");
        }
    }

    // A change that costs a keyframe waits until it is worth one. It is asked again with every frame: a target that came
    // to rest while a keyframe's effect was passing is followed once it has.
    private void ReopenIfWorthIt(EncoderSession session)
    {
        // Frame rate is set when an encoder opens; a source that changed pace reopens it. A keyframe itself disturbs
        // the pace measured, so as for a rate, only once its effect has passed.
        double opened = session.Held.FramesPerSecond;
        double pace = _target.FramesPerSecond;
        if (_standby.Reason is not null)
        {
            return;
        }

        if ((pace < opened * 0.8 || pace > opened * 1.2) && _policy.HasSettled(pace))
        {
            Reopen(session, "frame_rate");
        }
        else if (Info.RateChange != RateChange.InPlace && IsWorthReopening(session))
        {
            if (
                Info.RateChange == RateChange.Keyframe
                && TryRetarget(session, _target.BitsPerSecond)
            )
            {
                _policy.OnKeyframedChange();
            }
            else
            {
                Reopen(session, "rate");
            }
        }
    }

    private bool IsWorthReopening(EncoderSession session) =>
        _standby.Reason is null
        && _policy.IsWorthReopening(
            session.Held.BitsPerSecond,
            _target.BitsPerSecond,
            _target.FramesPerSecond
        );

    private void Reopen(EncoderSession session, string reason)
    {
        LogReopening(_logger, Info.ImplementationName, reason, _target.BitsPerSecond);
        _policy.OnKeyframedChange();
        _standby.Open(session, _target, reason);
    }

    private bool TryRetarget(EncoderSession session, long bitsPerSecond)
    {
        // With an alpha layer the encoder is told before the next frame.
        if (
            _setup.Ceiling is null
                ? !session.Encoder.TrySetRateControl(
                    bitsPerSecond,
                    bitsPerSecond,
                    _setup.BufferSize(bitsPerSecond)
                )
                : !session.Encoder.SupportsRateControlChanges
        )
        {
            return false;
        }

        session.Retargeted(bitsPerSecond);
        LogRateChanged(_logger, Info.ImplementationName, bitsPerSecond);
        return true;
    }

    // Before a frame of an alpha layer: the rate wanted now and the ceiling the encoder can take with it. The
    // encoder refuses a frame when the average is above the ceiling at any moment, so the ceiling goes up before
    // the average does.
    private void FollowCeiling(EncoderSession session, long pts)
    {
        if (_setup.Ceiling is not { } ceiling)
        {
            return;
        }

        RateTarget held = session.Held;
        TimeSpan passed = CodecTime.ToTimeSpan(Math.Max(0, pts - (session.GivenAt ?? pts)));
        long limit = Math.Max(
            ceiling.For(held, _setup.Configuration.Size),
            AlphaLayerCeiling.Fallen(session.Given.Ceiling, passed)
        );
        if (session.Given == (held.BitsPerSecond, limit))
        {
            return;
        }

        int buffer = _setup.BufferSize(held.BitsPerSecond);
        if (held.BitsPerSecond > session.Given.Average)
        {
            _ = session.Encoder.TrySetRateControl(session.Given.Average, limit, buffer);
        }

        if (session.Encoder.TrySetRateControl(held.BitsPerSecond, limit, buffer))
        {
            session.Given = (held.BitsPerSecond, limit);
            session.GivenAt = pts;
        }
    }

    // Encodes the prepared frame. An alpha layer refused for its ceiling loses this frame, and the next one opens the
    // encoder anew: with a higher ceiling when a second refusal soon after the first shows that it is too low.
    private void EncodePrepared(EncoderSession session, long pts, IEncodedVideoConsumer consumer)
    {
        try
        {
            foreach (FF.Packet packet in session.Encoder.Encode(session.Frame))
            {
                Emit(session, packet, consumer);
            }
        }
        catch (FF.FFmpegException exception) when (_setup.Ceiling is not null)
        {
            VideoSize size = _setup.Configuration.Size;
            RateTarget held = session.Held;
            bool again = _refusedAt is { } before && pts - before <= CodecTime.TicksPerSecond;
            _refusedAt = pts;
            long refused = Math.Max(session.Given.Ceiling, _setup.Ceiling.For(held, size));
            Close();
            if (again && !_setup.Ceiling.TryRaise(refused, size, held.FramesPerSecond))
            {
                throw;
            }

            if (_logger.IsEnabled(LogLevel.Information))
            {
                long raised = _setup.Ceiling.For(held, size);
                LogCeilingRaised(_logger, exception, Info.ImplementationName, refused, raised);
            }
        }
    }

    private void Drain(EncoderSession session, IEncodedVideoConsumer consumer)
    {
        foreach (FF.Packet packet in session.Encoder.Drain())
        {
            Emit(session, packet, consumer);
        }

        session.Release(long.MaxValue);
    }

    private void Emit(EncoderSession session, FF.Packet packet, IEncodedVideoConsumer consumer)
    {
        long pts = packet.PresentationTimestamp ?? _lastPts;
        session.Rate.OnOutput(packet.Data.Length);
        _policy.OnOutput(packet.Data.Length);
        consumer.OnEncoded(
            new EncodedVideoFrame(
                packet.Data,
                _setup.Configuration.Format.Codec,
                packet.IsKeyFrame,
                session.Timestamps.Find(pts)
            )
        );
        session.Release(pts);
    }

    // Closes the session once no worker is opening an encoder on its input; the next frame opens another.
    private void Close()
    {
        _standby.Discard();
        _session?.Dispose();
        _session = null;
        _keyframePending = true;
    }
}
