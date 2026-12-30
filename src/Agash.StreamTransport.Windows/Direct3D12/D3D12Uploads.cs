using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;
using static Agash.StreamTransport.Windows.Native.D3D12_RESOURCE_STATES;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>
/// Copies RGB pictures in memory into textures, through a ring of upload buffers. Each buffer is rewritten once
/// the copy out of it has run, so the CPU waits only when the GPU is that many frames behind.
/// </summary>
/// <param name="engine">The engine.</param>
internal sealed class D3D12Uploads(D3D12Engine engine) : IDisposable
{
    private const int BytesPerPixel = 4;

    private readonly UploadBuffer[] _buffers = new UploadBuffer[3];
    private int _next;

    /// <summary>Submits the copy of a picture into a texture of its size.</summary>
    /// <param name="frame">A BGRA or RGBA frame in memory.</param>
    /// <param name="texture">The texture.</param>
    /// <returns>The fence value the copy is done at.</returns>
    public ulong Upload(in VideoFrame frame, ComPtr<ID3D12Resource> texture)
    {
        Span<D3D12_PLACED_SUBRESOURCE_FOOTPRINT> footprint =
            stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[1];
        Span<uint> rows = stackalloc uint[1];
        ulong size = engine.Memory.Footprints(texture, footprint, rows);
        ref UploadBuffer buffer = ref _buffers[_next];
        _next = (_next + 1) % _buffers.Length;
        engine.WaitFor(buffer.Done);
        if (size > buffer.Size)
        {
            buffer.Buffer.Dispose();
            buffer = Map(size);
        }

        Write(in frame, buffer, footprint[0]);
        D3D12Recording commands = engine.Begin();
        commands.Transition(texture, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST);
        commands.CopyFromBuffer(texture, 0, buffer.Buffer, footprint[0]);
        commands.Transition(texture, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
        buffer.Done = engine.Submit();
        return buffer.Done;
    }

    public void Dispose()
    {
        foreach (UploadBuffer buffer in _buffers)
        {
            buffer.Buffer.Dispose();
        }
    }

    // The visible part of the picture, row by row at the texture's pitch.
    private static void Write(
        in VideoFrame frame,
        UploadBuffer buffer,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint
    )
    {
        _ = frame.Storage.TryGetValue(out CpuImage image);
        int stride = image.Planes[0].Stride;
        VideoRect visible = frame.Format.VisibleRect;
        int rowBytes = visible.Width * BytesPerPixel;
        int pitch = (int)footprint.Footprint.RowPitch;
        ReadOnlySpan<byte> pixels = frame.GetPlane(0)[
            ((visible.Y * stride) + (visible.X * BytesPerPixel))..
        ];

        // SAFETY: the buffer is mapped with its size, and the copy that last read it has run.
        Span<byte> target = unsafe(new Span<byte>(buffer.Mapped, (int)buffer.Size))[
            (int)footprint.Offset..
        ];
        if (stride == rowBytes && pitch == rowBytes)
        {
            pixels[..(rowBytes * visible.Height)].CopyTo(target);
            return;
        }

        for (int row = 0; row < visible.Height; row++)
        {
            pixels.Slice(row * stride, rowBytes).CopyTo(target[(row * pitch)..]);
        }
    }

    // Upload heaps stay mapped for their lifetime; the CPU only writes them.
    private UploadBuffer Map(ulong size)
    {
        ComPtr<ID3D12Resource> buffer = engine.Memory.CreateUploadBuffer(size);
        byte* mapped;
        D3D12_RANGE readsNothing = default;

        // SAFETY: the mapping lasts as long as the buffer.
        unsafe
        {
            buffer.Object.Map(0, &readsNothing, (void**)&mapped);
        }

        return new UploadBuffer
        {
            Buffer = buffer,
            Size = size,
            Mapped = mapped,
        };
    }

    // A buffer, and the fence value the last copy out of it is done at.
    [StructLayout(LayoutKind.Auto)]
    private struct UploadBuffer
    {
        public ComPtr<ID3D12Resource> Buffer;
        public ulong Size;
        public ulong Done;
        public byte* Mapped;
    }
}
