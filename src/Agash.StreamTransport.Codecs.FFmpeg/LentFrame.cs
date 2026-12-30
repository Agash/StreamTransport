using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// A kept frame in memory that FFmpeg reads in place: its planes stay where they are, and the producer gets them
// back, when FFmpeg drops its last reference.
internal sealed class LentFrame : IDisposable
{
    private readonly VideoFrameLease _lease;
    private readonly MemoryHandle[] _pins;

    private LentFrame(VideoFrameLease lease, int planes)
    {
        _lease = lease;
        _pins = new MemoryHandle[planes];
    }

    // Makes a frame of FFmpeg's the picture, in place where its producer's memory can be held at an address and
    // a copy in one of the pool's pictures where it cannot.
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "FFmpeg disposes it with its last reference to the frame; a frame that is copied or fails is disposed here."
    )]
    public static void Lend(in VideoFrame frame, FF.Frame destination, FF.FramePool pool)
    {
        _ = frame.Storage.TryGetValue(out CpuImage image);
        LentFrame lent = new(frame.Retain(), image.Planes.Count);
        try
        {
            VideoFrame kept = lent._lease.Frame;
            _ = kept.Storage.TryGetValue(out image);
            if (!lent.TryPin())
            {
                FFmpegFrames.CopyFrom(in kept, destination, pool);
                lent.Dispose();
                return;
            }

            ReadOnlySpan<MemoryHandle> pins = lent._pins;
            Span<FF.LentPlane> planes = stackalloc FF.LentPlane[pins.Length];
            for (int i = 0; i < pins.Length; i++)
            {
                int stride = image.Planes[i].Stride;
                (int left, int top) = PlaneLayout.Origin(
                    kept.Format.PixelFormat,
                    i,
                    kept.Format.VisibleRect
                );
                int start = (top * stride) + left;
                planes[i] = new FF.LentPlane(
                    unsafe((nint)pins[i].Pointer) + start,
                    kept.GetPlane(i).Length - start,
                    stride
                );
            }

            // SAFETY: the planes are held where they are until the lent frame is disposed, which FFmpeg does last.
            unsafe
            {
                destination.WrapPlanes(
                    kept.Format.VisibleRect.Width,
                    kept.Format.VisibleRect.Height,
                    Formats.ToFFmpeg(kept.Format.PixelFormat),
                    planes,
                    lent
                );
            }
        }
        catch
        {
            lent.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (MemoryHandle pin in _pins)
        {
            pin.Dispose();
        }

        _lease.Dispose();
    }

    private bool TryPin()
    {
        for (int i = 0; i < _pins.Length; i++)
        {
            if (!_lease.TryPinPlane(i, out _pins[i]))
            {
                return false;
            }
        }

        return true;
    }
}
