using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// What a batch lets go of once the GPU has run it, held as data rather than a delegate, so recording a frame
/// allocates nothing.
/// </summary>
internal readonly struct BatchRelease
{
    private readonly object? _owner;
    private readonly ImportCache.Entry? _entry;
    private readonly VkSemaphore _semaphore;
    private readonly VkDescriptorSet _set;

    private BatchRelease(
        object? owner,
        ImportCache.Entry? entry = null,
        VkSemaphore semaphore = default,
        VkDescriptorSet set = default
    )
    {
        _owner = owner;
        _entry = entry;
        _semaphore = semaphore;
        _set = set;
    }

    /// <summary>Disposes something.</summary>
    public static BatchRelease Of(IDisposable held) => new(held);

    /// <summary>Lets go of a hold on a pooled picture.</summary>
    public static BatchRelease Of(PooledDmaBuf picture) => new(picture);

    /// <summary>Lets go of an import.</summary>
    public static BatchRelease Of(ImportCache.Lease lease) => new(lease.Cache, lease.Entry);

    /// <summary>Returns a descriptor set.</summary>
    public static BatchRelease Of(DescriptorSets sets, VkDescriptorSet set) => new(sets, set: set);

    /// <summary>Destroys a semaphore.</summary>
    public static BatchRelease Of(VkSemaphore semaphore) => new(owner: null, semaphore: semaphore);

    /// <summary>Lets go.</summary>
    /// <param name="api">The device's functions.</param>
    public void Run(VkDeviceApi api)
    {
        switch (_owner)
        {
            case ImportCache cache:
                // ! A release of an import carries its entry.
                cache.Release(_entry!);
                break;
            case DescriptorSets sets:
                sets.Return(_set);
                break;
            case PooledDmaBuf picture:
                picture.Release();
                break;
            case IDisposable held:
                held.Dispose();
                break;
            default:
                api.vkDestroySemaphore(_semaphore);
                break;
        }
    }
}
