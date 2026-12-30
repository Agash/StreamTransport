using System.Text;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;
using static Vortice.Vulkan.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// A GPU that can do the package's work: it shares DMA-BUFs and has a compute queue. This answers what the GPU
/// offers; <see cref="VulkanEngine"/> does the work on it.
/// </summary>
internal sealed class VulkanGpu
{
    // Imports a caller's own memory as a buffer, so a read-back lands there without a CPU copy; used where the
    // GPU has it.
    private const string HostMemoryExtension = "VK_EXT_external_memory_host";
    private static readonly string[] _requiredExtensions =
    [
        "VK_KHR_external_memory_fd",
        "VK_EXT_external_memory_dma_buf",
        "VK_EXT_image_drm_format_modifier",
        "VK_EXT_queue_family_foreign",
        "VK_EXT_physical_device_drm",
        "VK_KHR_external_semaphore_fd",
    ];

    private static readonly Lazy<(VkInstance Instance, VkInstanceApi Api)> _instance = new(
        CreateInstance
    );

    private readonly VkInstanceApi _api = _instance.Value.Api;
    private readonly VkPhysicalDevice _physical;
    private readonly VkPhysicalDeviceMemoryProperties _memory;

    private VulkanGpu(
        VkPhysicalDevice physical,
        uint queueFamily,
        GpuIdentity identity,
        bool hostMemory
    )
    {
        _physical = physical;
        QueueFamily = queueFamily;
        Identity = identity;
        _api.vkGetPhysicalDeviceMemoryProperties(physical, out _memory);
        if (hostMemory)
        {
            // SAFETY: the chained structure is a local that outlives the call.
            unsafe
            {
                VkPhysicalDeviceExternalMemoryHostPropertiesEXT host = new();
                VkPhysicalDeviceProperties2 properties = new() { pNext = &host };
                _api.vkGetPhysicalDeviceProperties2(physical, &properties);
                HostImportAlignment = host.minImportedHostPointerAlignment;
            }
        }
    }

    /// <summary>Gets the GPU, as its DRM render node.</summary>
    public GpuIdentity Identity { get; }

    /// <summary>Gets the family of its compute queue.</summary>
    public uint QueueFamily { get; }

    /// <summary>
    /// Gets the alignment a host pointer and size need to be imported as a buffer, when the GPU imports host memory;
    /// null when it does not.
    /// </summary>
    public ulong? HostImportAlignment { get; }

    /// <summary>
    /// The GPU whose render node or primary node a DRM identity names, or the first that can do the work.
    /// </summary>
    /// <param name="wanted">A DRM device; null for the first suitable GPU.</param>
    /// <returns>The GPU.</returns>
    /// <exception cref="InvalidOperationException">No GPU here can do the work.</exception>
    /// <exception cref="ArgumentException">The identity is not a GPU of this system.</exception>
    public static VulkanGpu Find(GpuIdentity? wanted)
    {
        if (wanted is { Kind: not GpuIdentityKind.DrmDevice } other)
        {
            throw new ArgumentException($"{other} is not a DRM device.", nameof(wanted));
        }

        VkInstanceApi api = _instance.Value.Api;
        api.vkEnumeratePhysicalDevices(out uint count).CheckResult();
        var devices = new VkPhysicalDevice[count];
        api.vkEnumeratePhysicalDevices(devices).CheckResult();
        foreach (VkPhysicalDevice device in devices)
        {
            HashSet<string> extensions = Extensions(api, device);
            if (
                _requiredExtensions.All(extensions.Contains)
                && ComputeFamily(api, device) is { } family
                && Identify(api, device, wanted) is { } identity
            )
            {
                return new VulkanGpu(
                    device,
                    family,
                    identity,
                    extensions.Contains(HostMemoryExtension)
                );
            }
        }

        throw wanted is null
            ? new InvalidOperationException(
                $"No Vulkan GPU here has a compute queue and {string.Join(", ", _requiredExtensions)}."
            )
            : new ArgumentException(
                $"No Vulkan GPU here is DRM device {wanted.Value.Value}.",
                nameof(wanted)
            );
    }

    /// <summary>A device on the GPU, with one compute queue and timeline semaphores.</summary>
    /// <returns>The device's functions.</returns>
    public VkDeviceApi Open()
    {
        using VkStringArray extensions = new(
            HostImportAlignment is null
                ? _requiredExtensions
                : [.. _requiredExtensions, HostMemoryExtension]
        );

        // SAFETY: every pointer is to a local that outlives the call, and the names live until the array is
        // disposed.
        unsafe
        {
            float priority = 1;
            VkDeviceQueueCreateInfo queue = new()
            {
                queueFamilyIndex = QueueFamily,
                queueCount = 1,
                pQueuePriorities = &priority,
            };
            VkPhysicalDeviceVulkan12Features features = new() { timelineSemaphore = true };
            VkDeviceCreateInfo info = new()
            {
                pNext = &features,
                queueCreateInfoCount = 1,
                pQueueCreateInfos = &queue,
                enabledExtensionCount = extensions.Length,
                ppEnabledExtensionNames = extensions,
            };
            _api.vkCreateDevice(_physical, in info, out VkDevice device).CheckResult();
            return GetApi(_instance.Value.Instance, device);
        }
    }

    /// <summary>
    /// A host-visible, coherent memory type for staging, cached where the GPU has one: the CPU reads a read-back
    /// from it, and uncached (write-combined) memory reads tens of times slower.
    /// </summary>
    /// <param name="allowed">The memory types the buffer allows.</param>
    /// <returns>The memory type.</returns>
    /// <exception cref="InvalidOperationException">No allowed memory type is visible to the CPU.</exception>
    public uint HostMemoryType(uint allowed)
    {
        const VkMemoryPropertyFlags Coherent =
            VkMemoryPropertyFlags.HostVisible | VkMemoryPropertyFlags.HostCoherent;
        return FindMemoryType(allowed, Coherent | VkMemoryPropertyFlags.HostCached)
            ?? FindMemoryType(allowed, Coherent)
            ?? throw new InvalidOperationException("No memory type here is visible to the CPU.");
    }

    /// <summary>An allowed memory type, with the properties preferred where one has them.</summary>
    /// <param name="allowed">The memory types the image allows.</param>
    /// <param name="preferred">The properties preferred.</param>
    /// <returns>The memory type.</returns>
    /// <exception cref="InvalidOperationException">No memory type is allowed.</exception>
    public uint MemoryType(
        uint allowed,
        VkMemoryPropertyFlags preferred = VkMemoryPropertyFlags.None
    ) =>
        FindMemoryType(allowed, preferred)
        ?? FindMemoryType(allowed, VkMemoryPropertyFlags.None)
        ?? throw new InvalidOperationException("No memory type suits the image.");

    /// <summary>
    /// The DRM modifiers the GPU can use images of a format with, for what is asked, single-plane only: what a
    /// consumer here offers a producer to import.
    /// </summary>
    /// <param name="format">The format.</param>
    /// <param name="features">What the images are used for.</param>
    /// <returns>The modifiers.</returns>
    public ulong[] Modifiers(VkFormat format, VkFormatFeatureFlags features)
    {
        VkDrmFormatModifierPropertiesEXT[] modifiers;

        // SAFETY: the list is a local that outlives both calls, and the array it points at holds as many
        // modifiers as the first call counted.
        unsafe
        {
            VkDrmFormatModifierPropertiesListEXT list = new();
            VkFormatProperties2 properties = new() { pNext = &list };
            _api.vkGetPhysicalDeviceFormatProperties2(_physical, format, &properties);
            modifiers = new VkDrmFormatModifierPropertiesEXT[list.drmFormatModifierCount];
            fixed (VkDrmFormatModifierPropertiesEXT* first = modifiers)
            {
                list.pDrmFormatModifierProperties = first;
                _api.vkGetPhysicalDeviceFormatProperties2(_physical, format, &properties);
            }
        }

        return
        [
            .. modifiers
                .Where(modifier =>
                    modifier.drmFormatModifierPlaneCount == 1
                    && modifier.drmFormatModifierTilingFeatures.HasFlag(features)
                )
                .Select(modifier => modifier.drmFormatModifier),
        ];
    }

    private static (VkInstance Instance, VkInstanceApi Api) CreateInstance()
    {
        vkInitialize().CheckResult();

        // SAFETY: the application's description is a local that outlives the call.
        unsafe
        {
            VkApplicationInfo application = new() { apiVersion = VkVersion.Version_1_2 };
            VkInstanceCreateInfo info = new() { pApplicationInfo = &application };
            vkCreateInstance(in info, out VkInstance instance).CheckResult();
            return (instance, GetApi(instance));
        }
    }

    // The GPU's render node, or its primary node without one; null when it is not the GPU wanted.
    private static GpuIdentity? Identify(
        VkInstanceApi api,
        VkPhysicalDevice device,
        GpuIdentity? wanted
    )
    {
        VkPhysicalDeviceDrmPropertiesEXT drm = new();

        // SAFETY: the chained structure is a local that outlives the call.
        unsafe
        {
            VkPhysicalDeviceProperties2 properties = new() { pNext = &drm };
            api.vkGetPhysicalDeviceProperties2(device, &properties);
        }

        ulong render = DeviceNumber((uint)drm.renderMajor, (uint)drm.renderMinor);
        ulong primary = DeviceNumber((uint)drm.primaryMajor, (uint)drm.primaryMinor);
        return
            wanted is not { } id
            || (drm.hasRender && render == id.Value)
            || (drm.hasPrimary && primary == id.Value)
            ? GpuIdentity.FromDrmDevice(drm.hasRender ? render : primary)
            : null;
    }

    private static HashSet<string> Extensions(VkInstanceApi api, VkPhysicalDevice device)
    {
        api.vkEnumerateDeviceExtensionProperties(device, out uint count).CheckResult();
        var properties = new VkExtensionProperties[count];
        api.vkEnumerateDeviceExtensionProperties(device, properties).CheckResult();
        HashSet<string> names = [with(StringComparer.Ordinal)];
        fixed (VkExtensionProperties* extensions = properties)
        {
            for (int i = 0; i < properties.Length; i++)
            {
                // SAFETY: the name is an array of 256 bytes inside the structure, with a zero at its end.
                ReadOnlySpan<byte> name =
                    unsafe(
                    new ReadOnlySpan<byte>(
                        extensions[i].extensionName,
                        (int)VK_MAX_EXTENSION_NAME_SIZE
                    )
                );
                names.Add(Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]));
            }
        }

        return names;
    }

    private static uint? ComputeFamily(VkInstanceApi api, VkPhysicalDevice device)
    {
        api.vkGetPhysicalDeviceQueueFamilyProperties(device, out uint count);
        var families = new VkQueueFamilyProperties[count];
        api.vkGetPhysicalDeviceQueueFamilyProperties(device, families);
        int family = Array.FindIndex(families, candidate =>
            candidate.queueFlags.HasFlag(VkQueueFlags.Compute)
        );
        return family < 0 ? null : (uint)family;
    }

    // Linux's makedev: the major and minor split across a dev_t as glibc lays it out.
    private static ulong DeviceNumber(uint major, uint minor) =>
        ((ulong)(major & 0xfffff000) << 32)
        | ((ulong)(major & 0xfff) << 8)
        | ((ulong)(minor & 0xffffff00) << 12)
        | (minor & 0xff);

    private uint? FindMemoryType(uint allowed, VkMemoryPropertyFlags properties)
    {
        for (int i = 0; i < _memory.memoryTypeCount; i++)
        {
            if (
                (allowed & (1u << i)) != 0
                && _memory.memoryTypes[i].propertyFlags.HasFlag(properties)
            )
            {
                return (uint)i;
            }
        }

        return null;
    }
}
