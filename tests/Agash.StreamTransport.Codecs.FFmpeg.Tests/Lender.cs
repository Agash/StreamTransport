#pragma warning disable IDE0032 // Interlocked counts these from several threads, which a property cannot be passed to.
using System.Buffers;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

// A producer that lends its NV12 pictures as a camera driver does, and overwrites one once it has it back.
internal sealed class Lender : IVideoFrameRetainer
{
    private byte[] _current = [];
    private int _pinned;
    private int _released;
    private int _held;

    public int Pinned => Volatile.Read(ref _pinned);

    public int Released => Volatile.Read(ref _released);

    // Planes pinned now.
    public int Held => Volatile.Read(ref _held);

    // The first plane the producer cannot hold at an address.
    public int PinnablePlanes { get; init; } = int.MaxValue;

    public VideoFrame Frame(int index)
    {
        _current = Pictures.Make(PixelFormat.Nv12, index);
        return new VideoFrame(
            new CpuImage(PlaneLayout.Packed(PixelFormat.Nv12, Pictures.Size)),
            new VideoFormat(PixelFormat.Nv12, Pictures.Width, Pictures.Height),
            Pictures.Timestamp(index),
            _current,
            retainer: this
        );
    }

    public VideoFrameLease Retain(in VideoFrame frame) => new Lease(in frame, this, _current);

    private sealed class Hold(Lender lender, MemoryHandle plane) : IPinnable
    {
        private MemoryHandle _plane = plane;

        public MemoryHandle Pin(int elementIndex) => throw new NotSupportedException();

        public void Unpin()
        {
            _plane.Dispose();
            _ = Interlocked.Decrement(ref lender._held);
        }
    }

    private sealed class Lease(in VideoFrame frame, Lender lender, byte[] pixels)
        : VideoFrameLease(
            frame.Storage,
            frame.Format,
            frame.Timestamp,
            frame.Color,
            frame.Orientation,
            frame.Duration
        )
    {
        protected override ReadOnlySpan<byte> GetPlane(int index) =>
            pixels.AsSpan(Start(index), Start(index + 1) - Start(index));

        protected override bool TryPin(int index, out MemoryHandle pin)
        {
            if (index >= lender.PinnablePlanes)
            {
                pin = default;
                return false;
            }

            if (index == 0)
            {
                _ = Interlocked.Increment(ref lender._pinned);
            }

            _ = Interlocked.Increment(ref lender._held);
            MemoryHandle plane = pixels.AsMemory(Start(index)).Pin();
            // SAFETY: the array stays pinned until the handle below is disposed, which disposes this one.
            pin = unsafe(new MemoryHandle(plane.Pointer, pinnable: new Hold(lender, plane)));
            return true;
        }

        protected override void Release()
        {
            pixels.AsSpan().Clear();
            _ = Interlocked.Increment(ref lender._released);
        }

        private int Start(int plane)
        {
            if (plane == 0)
            {
                return 0;
            }

            return plane == 1 ? Pictures.Width * Pictures.Height : pixels.Length;
        }
    }
}
