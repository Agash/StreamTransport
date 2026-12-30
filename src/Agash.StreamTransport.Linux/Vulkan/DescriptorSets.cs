using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>A kernel's descriptor sets, each reused once the batch that bound it has run.</summary>
/// <param name="engine">The GPU.</param>
/// <param name="layout">The sets' layout.</param>
internal sealed class DescriptorSets(VulkanEngine engine, VkDescriptorSetLayout layout)
{
    private readonly Stack<VkDescriptorSet> _free = new();
    private readonly Lock _gate = new();

    /// <summary>A set no batch uses, to return once the batch that binds it has run.</summary>
    /// <returns>The set.</returns>
    public VkDescriptorSet Rent()
    {
        lock (_gate)
        {
            return _free.TryPop(out VkDescriptorSet set) ? set : engine.AllocateSet(layout);
        }
    }

    /// <summary>Takes back a set whose batch has run.</summary>
    /// <param name="set">The set.</param>
    public void Return(VkDescriptorSet set)
    {
        lock (_gate)
        {
            _free.Push(set);
        }
    }
}
