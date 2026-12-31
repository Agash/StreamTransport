#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Numerics;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// Memory of the caller's as a buffer the GPU copies into (VK_EXT_external_memory_host), for the length of one copy:
/// a read-back that lands where it is wanted without a CPU copy.
/// </summary>
internal readonly struct HostImport : IDisposable
{
    private readonly VulkanEngine _engine;
    private readonly VkDeviceMemory _memory;

    private HostImport(VulkanEngine engine, VkBuffer buffer, VkDeviceMemory memory)
    {
        _engine = engine;
        Buffer = buffer;
        _memory = memory;
    }

    /// <summary>Gets the buffer over the memory.</summary>
    public VkBuffer Buffer { get; }

    /// <summary>Imports memory, where the GPU can and the memory is aligned as it needs.</summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="pointer">The memory.</param>
    /// <param name="length">Its bytes.</param>
    /// <param name="import">The import.</param>
    /// <returns>False where the GPU does not take the memory.</returns>
    /// <safety>
    /// <paramref name="pointer"/> is to <paramref name="length"/> writable bytes that stay where they are until the
    /// import is disposed.
    /// </safety>
    public static unsafe bool TryCreate(
        VulkanEngine engine,
        byte* pointer,
        int length,
        out HostImport import
    )
    {
        import = default;
        if (
            engine.Gpu.HostImportAlignment is not { } alignment
            || (ulong)pointer % alignment != 0
            || (ulong)length % alignment != 0
        )
        {
            return false;
        }

        VkDeviceApi api = engine.Api;

        // SAFETY: every structure is a local that outlives the call it is given to, and the caller vouches for the
        // memory.
        unsafe
        {
            VkMemoryHostPointerPropertiesEXT host = new();
            VkResult known = api.vkGetMemoryHostPointerPropertiesEXT(
                VkExternalMemoryHandleTypeFlags.HostAllocationEXT,
                pointer,
                &host
            );
            VkExternalMemoryBufferCreateInfo external = new()
            {
                handleTypes = VkExternalMemoryHandleTypeFlags.HostAllocationEXT,
            };
            VkBufferCreateInfo info = new()
            {
                pNext = &external,
                size = (ulong)length,
                usage = VkBufferUsageFlags.TransferDst,
                sharingMode = VkSharingMode.Exclusive,
            };
            if (
                known != VkResult.Success
                || api.vkCreateBuffer(in info, out VkBuffer buffer) != VkResult.Success
            )
            {
                return false;
            }

            api.vkGetBufferMemoryRequirements(buffer, out VkMemoryRequirements requirements);
            uint types = requirements.memoryTypeBits & host.memoryTypeBits;
            VkImportMemoryHostPointerInfoEXT memoryAt = new()
            {
                handleType = VkExternalMemoryHandleTypeFlags.HostAllocationEXT,
                pHostPointer = pointer,
            };
            VkMemoryAllocateInfo allocate = new()
            {
                pNext = &memoryAt,
                allocationSize = (ulong)length,
                memoryTypeIndex = (uint)BitOperations.TrailingZeroCount(types),
            };
            if (
                types == 0
                || requirements.size > (ulong)length
                || api.vkAllocateMemory(&allocate, out VkDeviceMemory memory) != VkResult.Success
            )
            {
                api.vkDestroyBuffer(buffer);
                return false;
            }

            HostImport imported = new(engine, buffer, memory);
            if (api.vkBindBufferMemory(buffer, memory, 0) == VkResult.Success)
            {
                import = imported;
                return true;
            }

            imported.Dispose();
            return false;
        }
    }

    /// <summary>Ends the import, once the GPU has written the memory.</summary>
    public void Dispose()
    {
        _engine.Api.vkDestroyBuffer(Buffer);
        _engine.Api.vkFreeMemory(_memory);
    }
}
