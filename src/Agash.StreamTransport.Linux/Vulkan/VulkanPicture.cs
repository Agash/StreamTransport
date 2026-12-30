using Microsoft.Win32.SafeHandles;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// An image, its memory and the DMA-BUF it exports, shared by its planes and destroyed when the last of them goes.
/// </summary>
/// <param name="engine">The GPU.</param>
/// <param name="image">The image.</param>
/// <param name="memories">Its memory: one allocation, or one per plane of a disjoint image.</param>
/// <param name="exported">The DMA-BUF it exports; null for an imported picture.</param>
/// <param name="planes">How many planes share it.</param>
internal sealed class VulkanPicture(
    VulkanEngine engine,
    VkImage image,
    VkDeviceMemory[] memories,
    SafeFileHandle? exported,
    int planes
)
{
    private int _planes = planes;

    /// <summary>Gets the GPU.</summary>
    public VulkanEngine Engine { get; } = engine;

    /// <summary>Gets the image.</summary>
    public VkImage Image { get; } = image;

    /// <summary>Destroys an image and frees its memory.</summary>
    /// <param name="api">The device's functions.</param>
    /// <param name="image">The image.</param>
    /// <param name="memories">Its memory, with none for what was not allocated.</param>
    public static void Destroy(
        VkDeviceApi api,
        VkImage image,
        ReadOnlySpan<VkDeviceMemory> memories
    )
    {
        api.vkDestroyImage(image);
        foreach (VkDeviceMemory memory in memories)
        {
            if (memory != VkDeviceMemory.Null)
            {
                api.vkFreeMemory(memory);
            }
        }
    }

    /// <summary>Lets go of one plane's hold.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _planes) == 0)
        {
            Destroy(Engine.Api, Image, memories);
            exported?.Dispose();
        }
    }
}
