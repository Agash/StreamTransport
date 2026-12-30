using System.Buffers;
using Agash.StreamTransport.Media;
using CoreVideo;
using ObjCRuntime;

namespace Agash.StreamTransport.MacOS.AVFoundation;

/// <summary>
/// A camera frame kept by holding its pixel buffer, as VideoToolbox holds what it encodes: the capture pool does not
/// reuse a buffer while it is held, so the frame is read in place. One in memory keeps the buffer locked.
/// </summary>
internal sealed class PixelBufferFrameLease : VideoFrameLease
{
    private readonly CVPixelBuffer _buffer;
    private readonly bool _mapped;

    /// <summary>Keeps a frame.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="delivering">The buffer it is on, which this holds for itself.</param>
    public PixelBufferFrameLease(in VideoFrame frame, CVPixelBuffer delivering)
        : base(
            frame.Storage,
            frame.Format,
            frame.Timestamp,
            frame.Color,
            frame.Orientation,
            frame.Duration
        )
    {
        _buffer = Runtime.GetINativeObject<CVPixelBuffer>(delivering.Handle, owns: false)!;
        if (frame.Storage.Kind == VideoStorageKind.Cpu)
        {
            Lock(_buffer);
            _mapped = true;
        }
    }

    /// <summary>Maps a buffer for reading.</summary>
    /// <param name="buffer">The buffer.</param>
    public static void Lock(CVPixelBuffer buffer)
    {
        CVReturn result = buffer.Lock(CVPixelBufferLock.ReadOnly);
        if (result != CVReturn.Success)
        {
            throw new InvalidOperationException(
                $"The camera's buffer could not be read ({result})."
            );
        }
    }

    /// <summary>A plane of a locked buffer.</summary>
    /// <param name="buffer">The buffer, locked for as long as the span is used.</param>
    /// <param name="index">The plane.</param>
    /// <returns>Its rows.</returns>
    public static ReadOnlySpan<byte> PlaneOf(CVPixelBuffer buffer, int index) =>
        // SAFETY: Core Video's own address and size of the plane, mapped while the buffer is locked.
        unsafe(
            buffer.IsPlanar
                ? new ReadOnlySpan<byte>(
                    (void*)buffer.GetBaseAddress(index),
                    (int)buffer.GetBytesPerRowOfPlane(index) * (int)buffer.GetHeightOfPlane(index)
                )
                : new ReadOnlySpan<byte>(
                    (void*)buffer.BaseAddress,
                    (int)buffer.BytesPerRow * (int)buffer.Height
                )
        );

    /// <inheritdoc/>
    protected override ReadOnlySpan<byte> GetPlane(int index) =>
        _mapped ? PlaneOf(_buffer, index) : base.GetPlane(index);

    /// <inheritdoc/>
    protected override bool TryPin(int index, out MemoryHandle pin)
    {
        {
            if (!_mapped)
            {
                pin = default;
                return false;
            }

            // SAFETY: Core Video's own memory, mapped while this lease keeps the buffer locked.
            pin = unsafe(PinNative(GetPlane(index)));
            return true;
        }
    }

    /// <inheritdoc/>
    protected override void Release()
    {
        if (_mapped)
        {
            _ = _buffer.Unlock(CVPixelBufferLock.ReadOnly);
        }

        _buffer.Dispose();
    }
}
