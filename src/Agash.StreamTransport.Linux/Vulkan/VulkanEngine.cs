using System.Collections.Concurrent;
using Agash.StreamTransport.Conversion;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// A Vulkan device with what the package's processors, sources and sinks share on it: the compute queue, the
/// conversion kernels and the imports of producers' DMA-BUFs. There is one per GPU for the life of the process,
/// like the GPU itself; one whose GPU was lost is replaced for whoever asks next.
/// </summary>
internal sealed class VulkanEngine
{
    /// <summary>DRM_FORMAT_MOD_LINEAR: rows one after another, which every importer takes.</summary>
    public const ulong LinearModifier = DmaBufImage.LinearModifier;

    private static readonly ConcurrentDictionary<ulong, Lazy<VulkanEngine>> _engines = new();

    private readonly VkDescriptorPool _descriptors;

    private VulkanEngine(VulkanGpu gpu)
    {
        Gpu = gpu;
        Api = gpu.Open();
        Queue = new VulkanQueue(this);

        // Kernels reuse their sets once the batch that bound them has run, so each holds about as many as
        // batches are in flight.
        _descriptors = Api.vkCreateDescriptorPool(
            [
                new VkDescriptorPoolSize
                {
                    type = VkDescriptorType.StorageImage,
                    descriptorCount = 256,
                },
                new VkDescriptorPoolSize
                {
                    type = VkDescriptorType.CombinedImageSampler,
                    descriptorCount = 64,
                },
            ],
            maxSets: 64
        );
        Api.vkCreateSampler(
                new VkSamplerCreateInfo
                {
                    magFilter = VkFilter.Linear,
                    minFilter = VkFilter.Linear,
                    mipmapMode = VkSamplerMipmapMode.Nearest,
                    addressModeU = VkSamplerAddressMode.ClampToEdge,
                    addressModeV = VkSamplerAddressMode.ClampToEdge,
                    addressModeW = VkSamplerAddressMode.ClampToEdge,
                },
                out VkSampler sampler
            )
            .CheckResult();
        Sampler = sampler;
        RgbToYuv = new ComputeKernel<RgbToYuvParameters>(
            this,
            "RgbToYuv.spv",
            VkDescriptorType.CombinedImageSampler,
            VkDescriptorType.StorageImage,
            VkDescriptorType.StorageImage
        );
        YuvToRgb = new ComputeKernel<YuvToRgbParameters>(
            this,
            "YuvToRgb.spv",
            VkDescriptorType.StorageImage,
            VkDescriptorType.StorageImage,
            VkDescriptorType.StorageImage
        );
        Imports = new ImportCache(this);
    }

    /// <summary>Gets the GPU.</summary>
    public VulkanGpu Gpu { get; }

    /// <summary>Gets the GPU, as its DRM render node.</summary>
    public GpuIdentity Identity => Gpu.Identity;

    /// <summary>Gets the device's functions.</summary>
    public VkDeviceApi Api { get; }

    /// <summary>Gets the compute queue everything runs on.</summary>
    public VulkanQueue Queue { get; }

    /// <summary>Gets filters between texels and stays inside the image.</summary>
    public VkSampler Sampler { get; }

    /// <summary>Gets the conversion of BGRA or RGBA to NV12.</summary>
    public ComputeKernel<RgbToYuvParameters> RgbToYuv { get; }

    /// <summary>Gets the conversion of NV12 to BGRA or RGBA.</summary>
    public ComputeKernel<YuvToRgbParameters> YuvToRgb { get; }

    /// <summary>Gets producers' DMA-BUF pictures, imported once and reused while they keep coming back.</summary>
    public ImportCache Imports { get; }

    /// <summary>The engine of a GPU: the one a DRM device names, or the first that can do the work.</summary>
    /// <param name="device">A DRM device; null for the first suitable GPU.</param>
    /// <returns>The engine.</returns>
    /// <exception cref="InvalidOperationException">No GPU here can import and export DMA-BUFs.</exception>
    /// <exception cref="ArgumentException">The identity is not a GPU of this system.</exception>
    public static VulkanEngine For(GpuIdentity? device)
    {
        var gpu = VulkanGpu.Find(device);
        ulong id = gpu.Identity.Value;
        Lazy<VulkanEngine> shared = _engines.GetOrAdd(id, static (_, gpu) => Of(gpu), gpu);
        if (!shared.Value.Queue.IsLost)
        {
            return shared.Value;
        }

        _ = _engines.TryUpdate(id, Of(gpu), shared);
        return _engines[id].Value;

        static Lazy<VulkanEngine> Of(VulkanGpu gpu) => new(() => new VulkanEngine(gpu));
    }

    /// <summary>A new descriptor set of a layout, kept for the life of the engine.</summary>
    /// <param name="layout">The layout.</param>
    /// <returns>The set.</returns>
    public VkDescriptorSet AllocateSet(VkDescriptorSetLayout layout)
    {
        // SAFETY: the layout is a parameter, which outlives the call.
        unsafe
        {
            VkDescriptorSetAllocateInfo info = new()
            {
                descriptorPool = _descriptors,
                descriptorSetCount = 1,
                pSetLayouts = &layout,
            };
            Api.vkAllocateDescriptorSets(in info, out VkDescriptorSet set).CheckResult();
            return set;
        }
    }
}
