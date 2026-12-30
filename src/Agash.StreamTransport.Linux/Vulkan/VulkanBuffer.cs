using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// A buffer the CPU and the GPU both reach, mapped for its lifetime: the way in and out of images, since DMA-BUFs in
/// device memory need not be mappable.
/// </summary>
internal sealed class VulkanBuffer : IDisposable
{
    private readonly VulkanEngine _engine;
    private readonly VkDeviceMemory _memory;
    private readonly nint _mapped;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="VulkanBuffer"/> class: a buffer.</summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="size">Its bytes.</param>
    public VulkanBuffer(VulkanEngine engine, int size)
    {
        _engine = engine;
        Size = size;
        VkDeviceApi api = engine.Api;
        VkBufferCreateInfo info = new()
        {
            size = (ulong)size,
            usage = VkBufferUsageFlags.TransferSrc | VkBufferUsageFlags.TransferDst,
            sharingMode = VkSharingMode.Exclusive,
        };
        api.vkCreateBuffer(in info, out VkBuffer buffer).CheckResult();
        Handle = buffer;
        try
        {
            api.vkGetBufferMemoryRequirements(buffer, out VkMemoryRequirements requirements);

            // SAFETY: the structure and the address are locals that outlive the calls.
            unsafe
            {
                VkMemoryAllocateInfo allocate = new()
                {
                    allocationSize = requirements.size,
                    memoryTypeIndex = engine.Gpu.HostMemoryType(requirements.memoryTypeBits),
                };
                api.vkAllocateMemory(&allocate, out _memory).CheckResult();
                api.vkBindBufferMemory(buffer, _memory, 0).CheckResult();
                void* mapped;
                api.vkMapMemory(_memory, 0, (ulong)size, VkMemoryMapFlags.None, &mapped)
                    .CheckResult();
                _mapped = (nint)mapped;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the buffer.</summary>
    public VkBuffer Handle { get; }

    /// <summary>Gets its bytes.</summary>
    public int Size { get; }

    /// <summary>Whether the buffer is on a device.</summary>
    /// <param name="engine">The device.</param>
    /// <returns>Whether it is.</returns>
    public bool IsOn(VulkanEngine engine) => _engine == engine;

    /// <summary>The memory, for as long as the buffer is not disposed.</summary>
    /// <returns>The bytes.</returns>
    public Span<byte> Bytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // SAFETY: the memory stays mapped, over this many bytes, until the buffer is disposed.
        return unsafe(new Span<byte>((void*)_mapped, Size));
    }

    /// <summary>Frees the buffer, once the GPU is done with it.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine.Api.vkDestroyBuffer(Handle);
        if (_memory != VkDeviceMemory.Null)
        {
            // Freeing mapped memory unmaps it.
            _engine.Api.vkFreeMemory(_memory);
        }
    }
}
