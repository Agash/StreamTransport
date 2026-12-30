using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// Pictures of one format and size on exported DMA-BUFs, reused once nothing holds them: NV12 as a
/// luma and a chroma image, BGRA or RGBA as one.
/// </summary>
internal sealed class DmaBufPool : IDisposable
{
    private readonly VulkanEngine _engine;
    private readonly Stack<PooledDmaBuf> _free = new();
    private readonly Lock _gate = new();
    private bool _disposed;

    public DmaBufPool(VulkanEngine engine, PixelFormat format, VideoSize size)
    {
        _engine = engine;
        Format = format;
        Size = size;
    }

    public PixelFormat Format { get; }

    public VideoSize Size { get; }

    public bool Makes(PixelFormat format, VideoSize size) => Format == format && Size == size;

    /// <summary>A picture, held once; release it when done.</summary>
    public PooledDmaBuf Rent()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_free.TryPop(out PooledDmaBuf? picture))
            {
                picture = new PooledDmaBuf(this, Create());
            }

            picture.Held();
            return picture;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (PooledDmaBuf picture in _free)
            {
                picture.Destroy();
            }

            _free.Clear();
        }
    }

    internal void Return(PooledDmaBuf picture)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                picture.Destroy();
            }
            else
            {
                _free.Push(picture);
            }
        }
    }

    private VulkanImage[] Create() =>
        VulkanPictures.Export(
            _engine,
            PicturePlane.Of(Format, Size),
            VkImageUsageFlags.Storage
                | VkImageUsageFlags.Sampled
                | VkImageUsageFlags.TransferSrc
                | VkImageUsageFlags.TransferDst
        );
}
