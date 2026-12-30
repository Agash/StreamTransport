using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>Reads textures back for consumers in memory, through one buffer that grows as needed.</summary>
/// <param name="engine">The engine.</param>
internal sealed class D3D12Readback(D3D12Engine engine) : IDisposable
{
    private ComPtr<ID3D12Resource> _buffer;
    private ulong _size;

    /// <summary>
    /// Copies a texture into memory after the work submitted so far, waits for it, and hands it on from the mapped
    /// buffer; a consumer that keeps it copies it.
    /// </summary>
    /// <param name="texture">The texture.</param>
    /// <param name="format">Its picture's format.</param>
    /// <param name="colour">Its picture's colour.</param>
    /// <param name="frame">The frame it was made from.</param>
    /// <param name="consumer">Who takes it.</param>
    public void Deliver(
        ComPtr<ID3D12Resource> texture,
        VideoFormat format,
        VideoColor colour,
        in VideoFrame frame,
        IVideoFrameConsumer consumer
    )
    {
        int planes = format.PixelFormat == PixelFormat.Nv12 ? 2 : 1;
        Span<D3D12_PLACED_SUBRESOURCE_FOOTPRINT> footprints =
            stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[planes];
        Span<uint> rows = stackalloc uint[planes];
        ulong size = engine.Memory.Footprints(texture, footprints, rows);
        if (size > _size)
        {
            _buffer.Dispose();
            _buffer = default;
            _size = 0;
            _buffer = engine.Memory.CreateReadbackBuffer(size);
            _size = size;
        }

        D3D12Recording commands = engine.Begin();
        for (int plane = 0; plane < planes; plane++)
        {
            commands.CopyToBuffer(texture, (uint)plane, _buffer, in footprints[plane]);
        }

        engine.WaitFor(engine.Submit());
        byte* mapped;
        D3D12_RANGE everything = new() { Begin = 0, End = (nuint)size };

        // SAFETY: the copy has run, and the buffer stays mapped until the consumer returns.
        unsafe
        {
            _buffer.Object.Map(0, &everything, (void**)&mapped);
        }

        try
        {
            ReadOnlySpan<byte> bytes = unsafe(new ReadOnlySpan<byte>(mapped, (int)size));
            var result = VideoFrame.FromPlanes(
                format,
                frame.Timestamp,
                Plane(bytes, footprints[0], rows[0]),
                (int)footprints[0].Footprint.RowPitch,
                planes > 1 ? Plane(bytes, footprints[1], rows[1]) : default,
                planes > 1 ? (int)footprints[1].Footprint.RowPitch : 0,
                color: colour,
                orientation: frame.Orientation,
                duration: frame.Duration
            );
            consumer.OnFrame(in result);
        }
        finally
        {
            D3D12_RANGE wroteNothing = default;

            // SAFETY: nothing reads the mapping any more.
            unsafe
            {
                _buffer.Object.Unmap(0, &wroteNothing);
            }
        }
    }

    public void Dispose() => _buffer.Dispose();

    // The buffer ends with a plane's last row, which is not padded to the pitch.
    private static ReadOnlySpan<byte> Plane(
        ReadOnlySpan<byte> bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint,
        uint rows
    )
    {
        ReadOnlySpan<byte> start = bytes[(int)footprint.Offset..];
        return start[..Math.Min((int)(footprint.Footprint.RowPitch * rows), start.Length)];
    }
}
