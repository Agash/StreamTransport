using System.Buffers;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>A kept frame: its driver buffer stays the frame's until the lease and every lease shared from it go.</summary>
/// <param name="buffer">The buffer, held for the lease.</param>
/// <param name="frame">The frame.</param>
internal sealed class V4l2FrameLease(CaptureBuffer buffer, in VideoFrame frame)
    : VideoFrameLease(
        frame.Storage,
        frame.Format,
        frame.Timestamp,
        frame.Color,
        frame.Orientation,
        frame.Duration
    )
{
    /// <inheritdoc/>
    protected override ReadOnlySpan<byte> GetPlane(int index) => buffer.GetPlane(index);

    /// <inheritdoc/>
    protected override bool TryPin(int index, out MemoryHandle pin)
    {
        {
            // SAFETY: the driver's mapping, which lasts while the buffer is held.
            pin = unsafe(PinNative(GetPlane(index)));
            return true;
        }
    }

    /// <inheritdoc/>
    protected override void Release() => buffer.Release();
}
