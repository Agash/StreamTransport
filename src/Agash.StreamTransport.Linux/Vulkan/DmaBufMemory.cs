using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>Image memory shared as DMA-BUFs.</summary>
internal static class DmaBufMemory
{
    /// <summary>
    /// A producer's DMA-BUF as memory for an image, or for one plane of a disjoint image. The descriptor is
    /// duplicated: Vulkan takes the one it is given, and the producer keeps its own.
    /// </summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="descriptor">The DMA-BUF.</param>
    /// <param name="requirements">What the image or plane needs.</param>
    /// <param name="dedicated">The image the memory is only for; none for a plane.</param>
    /// <returns>The memory.</returns>
    public static VkDeviceMemory Import(
        VulkanEngine engine,
        int descriptor,
        VkMemoryRequirements requirements,
        VkImage dedicated
    )
    {
        int fd = Libc.Dup(descriptor);
        if (fd < 0)
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The DMA-BUF could not be duplicated (errno {Marshal.GetLastPInvokeError()})."
                )
            );
        }

        bool taken = false;
        try
        {
            // SAFETY: the chained structures are locals that outlive the calls.
            unsafe
            {
                VkMemoryFdPropertiesKHR properties = new();
                engine
                    .Api.vkGetMemoryFdPropertiesKHR(
                        VkExternalMemoryHandleTypeFlags.DmaBufEXT,
                        fd,
                        &properties
                    )
                    .CheckResult();
                VkMemoryDedicatedAllocateInfo dedication = new() { image = dedicated };
                VkImportMemoryFdInfoKHR import = new()
                {
                    pNext = dedicated != VkImage.Null ? &dedication : null,
                    handleType = VkExternalMemoryHandleTypeFlags.DmaBufEXT,
                    fd = fd,
                };
                VkMemoryAllocateInfo allocate = new()
                {
                    pNext = &import,
                    allocationSize = requirements.size,
                    memoryTypeIndex = engine.Gpu.MemoryType(
                        requirements.memoryTypeBits & properties.memoryTypeBits
                    ),
                };
                engine.Api.vkAllocateMemory(&allocate, out VkDeviceMemory memory).CheckResult();
                taken = true;
                return memory;
            }
        }
        finally
        {
            // Vulkan takes the descriptor only when the import succeeds.
            if (!taken)
            {
                _ = Libc.Close(fd);
            }
        }
    }

    /// <summary>Memory for one image, which can be exported.</summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="requirements">What the image needs.</param>
    /// <param name="image">The image; drivers want exported images on memory of their own.</param>
    /// <returns>The memory.</returns>
    public static VkDeviceMemory Allocate(
        VulkanEngine engine,
        VkMemoryRequirements requirements,
        VkImage image
    )
    {
        // SAFETY: the chained structures are locals that outlive the call.
        unsafe
        {
            VkMemoryDedicatedAllocateInfo dedicated = new() { image = image };
            VkExportMemoryAllocateInfo export = new()
            {
                pNext = &dedicated,
                handleTypes = VkExternalMemoryHandleTypeFlags.DmaBufEXT,
            };
            VkMemoryAllocateInfo allocate = new()
            {
                pNext = &export,
                allocationSize = requirements.size,
                memoryTypeIndex = engine.Gpu.MemoryType(
                    requirements.memoryTypeBits,
                    VkMemoryPropertyFlags.DeviceLocal
                ),
            };
            engine.Api.vkAllocateMemory(&allocate, out VkDeviceMemory memory).CheckResult();
            return memory;
        }
    }

    /// <summary>The DMA-BUF of memory made to be exported.</summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="memory">The memory.</param>
    /// <returns>The descriptor.</returns>
    public static SafeFileHandle Export(VulkanEngine engine, VkDeviceMemory memory)
    {
        // SAFETY: the structure and the descriptor are locals that outlive the call, and the descriptor is new.
        unsafe
        {
            VkMemoryGetFdInfoKHR info = new()
            {
                memory = memory,
                handleType = VkExternalMemoryHandleTypeFlags.DmaBufEXT,
            };
            int fd;
            engine.Api.vkGetMemoryFdKHR(&info, &fd).CheckResult();
            return new SafeFileHandle(fd, ownsHandle: true);
        }
    }
}
