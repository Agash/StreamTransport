using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// One batch of recorded GPU work, holding the queue until it ends. The batch in progress is the queue's, so a copy
/// of this view (a <see langword="using"/> variable is read-only) ends the same batch.
/// </summary>
/// <param name="engine">The GPU.</param>
internal readonly ref struct VulkanBatch(VulkanEngine engine)
{
    // VK_QUEUE_FAMILY_FOREIGN_EXT: whoever else uses the buffer, outside this Vulkan device.
    private const uint ForeignQueueFamily = ~2u;

    // How long a producer's GPU may still be writing a frame when it hands it over.
    private static readonly TimeSpan _producerTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Gets the command buffer being recorded.</summary>
    public VkCommandBuffer Commands => Slot.Commands;

    private BatchSlot Slot => engine.Queue.Recording;

    /// <summary>
    /// Makes the batch wait on the GPU for the producer of a picture it reads, or, to write it, for every user of
    /// it: on the frame's sync point when it carries one, otherwise on the DMA-BUF's implicit fences. A picture
    /// this engine wrote needs nothing: its queue runs in order.
    /// </summary>
    /// <param name="image">The picture.</param>
    /// <param name="write">Whether the batch writes it.</param>
    /// <exception cref="TimeoutException">
    /// The kernel cannot export the fences, and they did not clear in time.
    /// </exception>
    public void WaitFor(in DmaBufImage image, bool write = false)
    {
        BatchSlot slot = Slot;
        if (image.Sync is { } sync)
        {
            if (sync.AcquireSyncobj != engine.Queue.TimelineSyncobj)
            {
                slot.Waits.Add(
                    (
                        VulkanSemaphores.ImportTimeline(engine.Api, sync.AcquireSyncobj),
                        sync.AcquirePoint
                    )
                );
            }

            return;
        }

        int previous = -1;
        for (int i = 0; i < image.PlaneCount; i++)
        {
            int fd = image[i].Fd;
            if (fd == previous)
            {
                continue;
            }

            previous = fd;
            if (DmaBufFences.Export(fd, write) is { } fences)
            {
                slot.Waits.Add((VulkanSemaphores.ImportSyncFile(engine.Api, fences), 0));
            }
            else if (!DmaBufFences.Wait(fd, write, _producerTimeout))
            {
                throw new TimeoutException("The producer's GPU did not finish with the frame.");
            }
        }
    }

    /// <summary>
    /// Makes the batch signal a picture's acquire point when it has run: for a target that carries a sync point,
    /// such as a PipeWire buffer under explicit sync, whose consumer waits on that point on its own GPU instead of
    /// anyone waiting here.
    /// </summary>
    /// <param name="target">The sync point.</param>
    public void Signal(in DrmSyncTimeline target) =>
        Slot.Signals.Add(
            (
                VulkanSemaphores.ImportTimeline(engine.Api, target.AcquireSyncobj),
                target.AcquirePoint
            )
        );

    /// <summary>Disposes something once the GPU has run the batch.</summary>
    /// <param name="held">What the batch reads or writes, such as a retained frame.</param>
    public void Then(IDisposable held) => Slot.Releases.Add(BatchRelease.Of(held));

    /// <summary>Lets go of a hold on a pooled picture once the GPU has run the batch.</summary>
    /// <param name="picture">The picture.</param>
    public void Then(PooledDmaBuf picture) => Slot.Releases.Add(BatchRelease.Of(picture));

    /// <summary>Lets go of an imported picture once the GPU has run the batch.</summary>
    /// <param name="lease">The import.</param>
    public void Then(ImportCache.Lease lease) => Slot.Releases.Add(BatchRelease.Of(lease));

    /// <summary>Returns a descriptor set once the GPU has run the batch.</summary>
    /// <param name="sets">Where the set came from.</param>
    /// <param name="set">The set.</param>
    public void Then(DescriptorSets sets, VkDescriptorSet set) =>
        Slot.Releases.Add(BatchRelease.Of(sets, set));

    /// <summary>
    /// Takes images from their other users: their contents are kept, in the general layout every use here reads and
    /// writes them in.
    /// </summary>
    /// <param name="images">The images.</param>
    public void Acquire(params ReadOnlySpan<VulkanImage> images) =>
        Barrier(
            images,
            ForeignQueueFamily,
            engine.Gpu.QueueFamily,
            VkAccessFlags.None,
            VkAccessFlags.ShaderRead
                | VkAccessFlags.ShaderWrite
                | VkAccessFlags.TransferRead
                | VkAccessFlags.TransferWrite,
            VkPipelineStageFlags.TopOfPipe,
            VkPipelineStageFlags.ComputeShader | VkPipelineStageFlags.Transfer
        );

    /// <summary>Hands images back to their other users once this device's work on them is recorded.</summary>
    /// <param name="images">The images.</param>
    public void Release(params ReadOnlySpan<VulkanImage> images) =>
        Barrier(
            images,
            engine.Gpu.QueueFamily,
            ForeignQueueFamily,
            VkAccessFlags.ShaderWrite | VkAccessFlags.TransferWrite,
            VkAccessFlags.None,
            VkPipelineStageFlags.ComputeShader | VkPipelineStageFlags.Transfer,
            VkPipelineStageFlags.BottomOfPipe
        );

    /// <summary>Makes what copies wrote into images visible to the kernels that read them.</summary>
    /// <param name="images">The images.</param>
    public void Written(params ReadOnlySpan<VulkanImage> images) =>
        Barrier(
            images,
            engine.Gpu.QueueFamily,
            engine.Gpu.QueueFamily,
            VkAccessFlags.TransferWrite,
            VkAccessFlags.ShaderRead,
            VkPipelineStageFlags.Transfer,
            VkPipelineStageFlags.ComputeShader
        );

    /// <summary>Fills an image from a buffer that holds its rows, tightly packed.</summary>
    /// <param name="source">The buffer.</param>
    /// <param name="destination">The image.</param>
    public void Copy(VulkanBuffer source, VulkanImage destination) =>
        engine.Api.vkCmdCopyBufferToImage(
            Commands,
            source.Handle,
            destination.Image,
            VkImageLayout.General,
            [Region(destination, 0, 0)],
            1
        );

    /// <summary>Fills an image from a part of another as large.</summary>
    /// <param name="source">The image copied from.</param>
    /// <param name="left">Where the part starts, in texels.</param>
    /// <param name="top">Where the part starts, in rows.</param>
    /// <param name="destination">The image filled.</param>
    public void Copy(VulkanImage source, int left, int top, VulkanImage destination)
    {
        VkImageCopy region = new()
        {
            srcSubresource = new VkImageSubresourceLayers(source.Aspect, 0, 0, 1),
            srcOffset = new VkOffset3D(left, top, 0),
            dstSubresource = new VkImageSubresourceLayers(destination.Aspect, 0, 0, 1),
            extent = new VkExtent3D(destination.Width, destination.Height, 1),
        };

        // SAFETY: one region is stated and given, a local that outlives the call.
        unsafe
        {
            engine.Api.vkCmdCopyImage(
                Commands,
                source.Image,
                VkImageLayout.General,
                destination.Image,
                VkImageLayout.General,
                1,
                &region
            );
        }
    }

    /// <summary>Writes a part of an image into a buffer.</summary>
    /// <param name="source">The image.</param>
    /// <param name="left">Where the part starts, in texels.</param>
    /// <param name="top">Where the part starts, in rows.</param>
    /// <param name="size">The part's size.</param>
    /// <param name="destination">The buffer.</param>
    /// <param name="offset">Where its first row goes, in bytes.</param>
    /// <param name="stride">Bytes from one row to the next in the buffer, whole texels.</param>
    public void Copy(
        VulkanImage source,
        int left,
        int top,
        VideoSize size,
        VkBuffer destination,
        int offset,
        int stride
    )
    {
        VkBufferImageCopy region = Region(source, left, top) with
        {
            bufferOffset = (ulong)offset,
            bufferRowLength = (uint)(stride / source.TexelBytes),
            imageExtent = new VkExtent3D(size.Width, size.Height, 1),
        };

        // SAFETY: one region is stated and given, a local that outlives the call.
        unsafe
        {
            engine.Api.vkCmdCopyImageToBuffer(
                Commands,
                source.Image,
                VkImageLayout.General,
                destination,
                1,
                &region
            );
        }
    }

    /// <summary>Runs the batch without waiting for it.</summary>
    /// <returns>The timeline value the batch signals when it has run.</returns>
    public ulong Submit() => engine.Queue.Submit();

    /// <summary>Runs the batch and waits until the GPU has run it: for a reader on the CPU.</summary>
    public void SubmitAndWait() => engine.Queue.Wait(Submit());

    /// <summary>Ends a batch that was not submitted, discarding what was recorded.</summary>
    public void Dispose() => engine.Queue.Abandon();

    private static VkBufferImageCopy Region(VulkanImage image, int left, int top) =>
        new()
        {
            imageSubresource = new VkImageSubresourceLayers(image.Aspect, 0, 0, 1),
            imageOffset = new VkOffset3D(left, top, 0),
            imageExtent = new VkExtent3D(image.Width, image.Height, 1),
        };

    private void Barrier(
        ReadOnlySpan<VulkanImage> images,
        uint fromFamily,
        uint toFamily,
        VkAccessFlags fromAccess,
        VkAccessFlags toAccess,
        VkPipelineStageFlags fromStage,
        VkPipelineStageFlags toStage
    )
    {
        // The planes of a multi-planar picture are one image, which takes one barrier.
        Span<VkImageMemoryBarrier> barriers = stackalloc VkImageMemoryBarrier[images.Length];
        int count = 0;
        for (int i = 0; i < images.Length; i++)
        {
            if (i > 0 && images[i].Image == images[i - 1].Image)
            {
                continue;
            }

            barriers[count++] = new VkImageMemoryBarrier
            {
                srcAccessMask = fromAccess,
                dstAccessMask = toAccess,
                oldLayout = VkImageLayout.General,
                newLayout = VkImageLayout.General,
                srcQueueFamilyIndex = fromFamily,
                dstQueueFamilyIndex = toFamily,
                image = images[i].Image,
                subresourceRange = new VkImageSubresourceRange(
                    VkImageAspectFlags.Color,
                    0,
                    1,
                    0,
                    1
                ),
            };
        }

        engine.Api.vkCmdPipelineBarrier(
            Commands,
            fromStage,
            toStage,
            VkDependencyFlags.None,
            [],
            [],
            barriers[..count]
        );
    }
}
