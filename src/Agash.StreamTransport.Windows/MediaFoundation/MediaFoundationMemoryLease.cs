using System.Buffers;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>A kept frame in memory, read where the camera put it.</summary>
/// <param name="memory">The picture, held for the lease.</param>
/// <param name="frame">The frame.</param>
internal sealed class MediaFoundationMemoryLease(MediaFoundationMemory memory, in VideoFrame frame)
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
    protected override ReadOnlySpan<byte> GetPlane(int index) => memory.GetPlane(index);

    /// <inheritdoc/>
    protected override bool TryPin(int index, out MemoryHandle pin)
    {
        // SAFETY: Media Foundation's own memory, locked while the picture is held.
        pin = unsafe(PinNative(GetPlane(index)));
        return true;
    }

    /// <inheritdoc/>
    protected override void Release() => memory.Release();
}
