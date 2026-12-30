using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>Brings one stream's pictures in memory to the GPU, for the conversion in the same batch.</summary>
/// <param name="engine">The GPU.</param>
internal sealed class VulkanUploads(VulkanEngine engine) : IDisposable
{
    private readonly VulkanBufferPool _buffers = new(engine);
    private DmaBufPool? _pictures;

    /// <summary>
    /// Records the copy of a staged picture into an image, which the batch may then read. The batch lets go of the
    /// picture once it has run.
    /// </summary>
    /// <param name="batch">The batch.</param>
    /// <param name="staged">The picture.</param>
    /// <returns>The image.</returns>
    public static VulkanImage Record(in VulkanBatch batch, Staged staged)
    {
        batch.Then(staged.Buffer);
        batch.Then(staged.Picture);
        VulkanImage image = staged.Picture.Planes[0];
        batch.Acquire(image);
        batch.Copy(staged.Buffer.Buffer, image);
        batch.Written(image);
        return image;
    }

    /// <summary>Copies a frame's visible picture into a buffer the GPU reads.</summary>
    /// <param name="frame">A BGRA or RGBA frame in memory.</param>
    /// <returns>The picture, to record into one batch.</returns>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The staged picture carries the buffer to the batch that reads it, or to Discard."
    )]
    public Staged Stage(in VideoFrame frame)
    {
        VideoRect visible = frame.Format.VisibleRect;
        VideoSize size = new(visible.Width, visible.Height);
        PixelFormat format = frame.Format.PixelFormat;
        if (_pictures?.Makes(format, size) != true)
        {
            _pictures?.Dispose();
            _pictures = new DmaBufPool(engine, format, size);
        }

        _ = frame.Storage.TryGetValue(out CpuImage memory);
        int stride = memory.Planes[0].Stride;
        int rowBytes = size.Width * 4;
        ReadOnlySpan<byte> pixels = frame.GetPlane(0)[((visible.Y * stride) + (visible.X * 4))..];
        VulkanBufferPool.Rented buffer = _buffers.Rent(rowBytes * size.Height);
        try
        {
            Span<byte> rows = buffer.Buffer.Bytes();
            if (stride == rowBytes)
            {
                pixels[..(rowBytes * size.Height)].CopyTo(rows);
            }
            else
            {
                for (int row = 0; row < size.Height; row++)
                {
                    pixels.Slice(row * stride, rowBytes).CopyTo(rows[(row * rowBytes)..]);
                }
            }

            return new Staged(buffer, _pictures.Rent());
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    /// <summary>Frees what no batch uses, and the rest once its batch has run.</summary>
    public void Dispose()
    {
        _buffers.Dispose();
        _pictures?.Dispose();
    }

    /// <summary>A picture in a buffer, with the image it goes into.</summary>
    /// <param name="Buffer">The buffer.</param>
    /// <param name="Picture">The image.</param>
    internal readonly record struct Staged(VulkanBufferPool.Rented Buffer, PooledDmaBuf Picture)
    {
        /// <summary>Lets go of a picture no batch took.</summary>
        public void Discard()
        {
            Buffer.Dispose();
            Picture.Release();
        }
    }
}
