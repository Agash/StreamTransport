using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// Moving pictures between the Media frame model and FFmpeg frames.
internal static class FFmpegFrames
{
    // A borrowed view of an FFmpeg frame's planes as a CPU frame.
    public static VideoFrame View(
        FF.Frame frame,
        VideoFormat format,
        MediaTimestamp timestamp,
        VideoColor color,
        IVideoFrameRetainer? retainer
    )
    {
        int count = PlaneLayout.PlaneCount(format.PixelFormat);
        return VideoFrame.FromPlanes(
            format,
            timestamp,
            Plane(frame, format.PixelFormat, 0),
            Stride(frame, 0),
            count > 1 ? Plane(frame, format.PixelFormat, 1) : default,
            count > 1 ? Stride(frame, 1) : 0,
            count > 2 ? Plane(frame, format.PixelFormat, 2) : default,
            count > 2 ? Stride(frame, 2) : 0,
            count > 3 ? Plane(frame, format.PixelFormat, 3) : default,
            count > 3 ? Stride(frame, 3) : 0,
            color,
            retainer: retainer
        );
    }

    // A plane's rows with the space between them, as long as the frame holds its buffers.
    public static ReadOnlySpan<byte> Plane(FF.Frame frame, PixelFormat format, int plane)
    {
        FF.ReadOnlyImagePlane view = frame.GetPlane(plane);
        if (view.Stride < 0)
        {
            throw new NotSupportedException("Pictures stored bottom row first are not supported.");
        }

        // SAFETY: a plane is a whole number of rows of its stride, from its first byte.
        return unsafe(
            MemoryMarshal.CreateReadOnlySpan(
                in MemoryMarshal.GetReference(view.GetRow(0)),
                view.Stride * PlaneLayout.PlaneRows(format, plane, frame.Height)
            )
        );
    }

    // Copies a CPU frame's planes into an FFmpeg frame allocated for them.
    // The destination's picture comes from the pool: a new buffer for every frame would be megabytes of
    // fresh pages faulted in on the first write, and one the encoder still holds stays its own.
    public static void CopyFrom(in VideoFrame frame, FF.Frame destination, FF.FramePool pool)
    {
        if (!frame.Storage.TryGetValue(out CpuImage image))
        {
            throw new ArgumentException("The frame is not in CPU memory.", nameof(frame));
        }

        VideoSize size = new(frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height);
        pool.RentTo(
            destination,
            size.Width,
            size.Height,
            Formats.ToFFmpeg(frame.Format.PixelFormat)
        );
        for (int plane = 0; plane < image.Planes.Count; plane++)
        {
            ReadOnlySpan<byte> source = frame.GetPlane(plane);
            int stride = image.Planes[plane].Stride;
            FF.ImagePlane target = destination.GetWritablePlane(plane);
            int rowLength = target.RowLength;
            (int left, int top) = PlaneLayout.Origin(
                frame.Format.PixelFormat,
                plane,
                frame.Format.VisibleRect
            );
            for (int row = 0; row < target.Height; row++)
            {
                source.Slice(((top + row) * stride) + left, rowLength).CopyTo(target.GetRow(row));
            }
        }
    }

    private static int Stride(FF.Frame frame, int plane) => frame.GetPlane(plane).Stride;
}
