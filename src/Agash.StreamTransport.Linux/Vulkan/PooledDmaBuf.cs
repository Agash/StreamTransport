using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// A pooled picture, counted: the producer holds it while it delivers the frame, and each kept frame
/// holds it again. It returns to its pool when the last holder releases it.
/// </summary>
internal sealed class PooledDmaBuf(DmaBufPool pool, VulkanImage[] planes)
{
    private int _holds;

    public VulkanImage[] Planes { get; } = planes;

    public void Hold() => Interlocked.Increment(ref _holds);

    public void Release()
    {
        if (Interlocked.Decrement(ref _holds) == 0)
        {
            pool.Return(this);
        }
    }

    /// <summary>The picture as DMA-BUF storage on its GPU, ready at a sync point when one is given.</summary>
    public DmaBufImage Describe(GpuIdentity device, DrmSyncTimeline? ready = null) =>
        VulkanPictures.Describe(Planes, pool.Format, device, ready);

    internal void Held() => _holds = 1;

    internal void Destroy()
    {
        foreach (VulkanImage plane in Planes)
        {
            plane.Dispose();
        }
    }
}
