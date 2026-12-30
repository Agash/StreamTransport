using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// A running encoder with what feeds it and what it still reads. The input outlives the encoders that follow one
/// another on it.
/// </summary>
/// <param name="opened">The encoder.</param>
/// <param name="input">What brings frames to it.</param>
/// <param name="storage">The storage those frames have.</param>
/// <param name="color">The colour the stream signals, kept across reopens.</param>
internal sealed class EncoderSession(
    OpenedEncoder opened,
    EncoderInput input,
    VideoStorageKind storage,
    VideoColor color
) : IDisposable
{
    // GPU frames the encoder reads after Encode returns, kept until the packet made from each comes out.
    private readonly Queue<(long Pts, VideoFrameLease Frame)> _reading = new();

    /// <summary>Gets the encoder.</summary>
    public FF.Encoder Encoder { get; private set; } = opened.Encoder;

    /// <summary>Gets the rate the encoder holds: the one it was opened at, or last took while running.</summary>
    public RateTarget Held { get; private set; } = opened.Rate;

    /// <summary>Gets when the running encoder is given a rate, and which.</summary>
    public EncoderRate Rate { get; private set; } = new(opened.Rate.BitsPerSecond);

    /// <summary>
    /// Gets or sets what the running encoder was last given for an alpha layer; no ceiling before it was given one
    /// while running.
    /// </summary>
    public (long Average, long Ceiling) Given { get; set; } = (opened.Rate.BitsPerSecond, 0);

    /// <summary>Gets or sets the pts of the frame it was given with.</summary>
    public long? GivenAt { get; set; }

    /// <summary>Gets the colour the stream signals.</summary>
    public VideoColor Color { get; } = color;

    /// <summary>Gets the input.</summary>
    public EncoderInput Input { get; } = input;

    /// <summary>Gets the storage of the frames it takes.</summary>
    public VideoStorageKind Storage { get; } = storage;

    /// <summary>Gets the frame each picture is handed over in.</summary>
    public FF.Frame Frame { get; } = new();

    /// <summary>Gets the capture times of the frames inside.</summary>
    public TimestampRing Timestamps { get; } = new();

    /// <summary>Gets a value indicating whether the running encoder was given a frame.</summary>
    public bool HasStarted { get; private set; }

    /// <summary>Makes the next frame ready to be encoded.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="pts">Its pts.</param>
    /// <param name="keyframe">Whether it is to be a keyframe.</param>
    public void Prepare(in VideoFrame frame, long pts, bool keyframe)
    {
        Frame.Reset();
        if (frame.Storage.Kind == VideoStorageKind.Cpu)
        {
            Input.Prepare(in frame, pts, Frame);
        }
        else
        {
            // A GPU frame is read after Encode returns, so the encoder reads the frame it keeps: the producer's
            // own buffer where the producer can lend it, a copy only where the producer must overwrite it in place.
            VideoFrameLease kept = frame.Retain();
            try
            {
                VideoFrame read = kept.Frame;
                Input.Prepare(in read, pts, Frame);
            }
            catch
            {
                kept.Dispose();
                throw;
            }

            _reading.Enqueue((pts, kept));
        }

        Timestamps.Add(pts, frame.Timestamp);
        Frame.PresentationTimestamp = pts;
        Frame.TimeBase = CodecTime.Base;
        Frame.PictureType = keyframe ? FF.PictureType.I : FF.PictureType.None;
        HasStarted = true;
    }

    /// <summary>Releases the frames of every packet up to and including a pts: the encoder has read them.</summary>
    /// <param name="pts">The pts.</param>
    public void Release(long pts)
    {
        Input.Read(pts);
        while (_reading.TryPeek(out (long Pts, VideoFrameLease Frame) oldest) && oldest.Pts <= pts)
        {
            _ = _reading.Dequeue();
            oldest.Frame.Dispose();
        }
    }

    /// <summary>The running encoder took a rate.</summary>
    /// <param name="bitsPerSecond">The rate.</param>
    public void Retargeted(long bitsPerSecond) =>
        Held = Held with { BitsPerSecond = bitsPerSecond };

    /// <summary>
    /// Goes on with the next encoder on the same input, after the running one has been drained. The drained one is
    /// closed on a worker: closing waits for its GPU work, and it holds its own references to the input's device and
    /// frames.
    /// </summary>
    /// <param name="next">The next encoder.</param>
    public void Replace(OpenedEncoder next)
    {
        _ = ThreadPool.UnsafeQueueUserWorkItem(
            static drained => drained.Dispose(),
            Encoder,
            preferLocal: false
        );
        Encoder = next.Encoder;
        Held = next.Rate;
        Rate = new EncoderRate(next.Rate.BitsPerSecond);
        Given = (next.Rate.BitsPerSecond, 0);
        GivenAt = null;
        HasStarted = false;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Encoder.Dispose();
        Frame.Dispose();
        Release(long.MaxValue);
        Input.Dispose();
    }
}
