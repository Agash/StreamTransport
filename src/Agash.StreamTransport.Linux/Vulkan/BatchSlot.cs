using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>A command buffer, and what the batch recorded into it waits on, signals and holds.</summary>
/// <param name="commands">The command buffer.</param>
internal sealed class BatchSlot(VkCommandBuffer commands)
{
    /// <summary>Gets the command buffer.</summary>
    public VkCommandBuffer Commands { get; } = commands;

    /// <summary>Gets or sets the timeline value of the last batch submitted in the slot.</summary>
    public ulong Value { get; set; }

    /// <summary>Gets the points the batch waits on, each on a semaphore of the batch's own.</summary>
    public List<(VkSemaphore Semaphore, ulong Value)> Waits { get; } = [];

    /// <summary>Gets the points the batch signals, each on a semaphore of the batch's own.</summary>
    public List<(VkSemaphore Semaphore, ulong Value)> Signals { get; } = [];

    /// <summary>Gets what to let go of once the batch has run.</summary>
    public List<BatchRelease> Releases { get; } = [];

    /// <summary>Lets go of the batch's semaphores with what else it holds.</summary>
    public void ReleaseSemaphores()
    {
        foreach ((VkSemaphore semaphore, _) in Waits)
        {
            Releases.Add(BatchRelease.Of(semaphore));
        }

        foreach ((VkSemaphore semaphore, _) in Signals)
        {
            Releases.Add(BatchRelease.Of(semaphore));
        }

        Waits.Clear();
        Signals.Clear();
    }
}
