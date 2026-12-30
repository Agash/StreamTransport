using System.Buffers;
using System.Collections.Concurrent;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// A frame kept by reference: the lease's own FFmpeg frame refers to the buffers or surface, which stay
// alive until the lease is disposed. The frame is emptied on release and the lease pooled, so keeping a
// frame allocates nothing once warm, managed or native.
internal sealed class FFmpegFrameLease : VideoFrameLease, IVideoFrameRetainer
{
    // Released leases, for the next frame kept.
    private static readonly ConcurrentBag<FFmpegFrameLease> _spare = [];

    private readonly FF.Frame _frame = new();

    private FFmpegFrameLease(in VideoFrame frame)
        : base(
            frame.Storage,
            frame.Format,
            frame.Timestamp,
            frame.Color,
            frame.Orientation,
            frame.Duration
        ) { }

    protected override IVideoFrameRetainer KeepAgain => this;

    // A lease on a frame, holding another reference to the source's buffers.
    public static FFmpegFrameLease Of(in VideoFrame frame, FF.Frame source)
    {
        if (_spare.TryTake(out FFmpegFrameLease? lease))
        {
            lease.Reuse(in frame);
        }
        else
        {
            lease = new FFmpegFrameLease(in frame);
        }

        lease._frame.Reference(source);
        return lease;
    }

    public VideoFrameLease Retain(in VideoFrame frame) => Of(in frame, _frame);

    protected override ReadOnlySpan<byte> GetPlane(int index) =>
        FFmpegFrames.Plane(_frame, Format.PixelFormat, index);

    protected override bool TryPin(int index, out MemoryHandle pin)
    {
        {
            // SAFETY: FFmpeg's own memory, which the lease's frame refers to.
            pin = unsafe(PinNative(GetPlane(index)));
            return true;
        }
    }

    protected override void Release()
    {
        _frame.Reset();
        _spare.Add(this);
    }
}
