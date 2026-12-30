using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>A compute pipeline that reads and writes images, with its parameters as push constants.</summary>
/// <typeparam name="TParameters">The parameters, as the shader lays them out.</typeparam>
internal sealed class ComputeKernel<TParameters>
    where TParameters : unmanaged
{
    private readonly VulkanEngine _engine;
    private readonly VkDescriptorType[] _bindings;
    private readonly DescriptorSets _sets;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    /// <summary>Initializes a new instance of the <see cref="ComputeKernel{TParameters}"/> class: a kernel from the assembly's SPIR-V.</summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="spirv">The resource's name.</param>
    /// <param name="bindings">What the shader binds, one image each, from binding 0 on.</param>
    public ComputeKernel(VulkanEngine engine, string spirv, params VkDescriptorType[] bindings)
    {
        _engine = engine;
        _bindings = bindings;
        VkDescriptorSetLayout setLayout = CreateSetLayout(engine.Api, bindings);
        _sets = new DescriptorSets(engine, setLayout);
        engine
            .Api.vkCreatePipelineLayout(
                [setLayout],
                [
                    new VkPushConstantRange
                    {
                        stageFlags = VkShaderStageFlags.Compute,
                        size = (uint)Unsafe.SizeOf<TParameters>(),
                    },
                ],
                out _layout
            )
            .CheckResult();
        _pipeline = CreatePipeline(engine.Api, _layout, Resource(spirv));
    }

    /// <summary>Records one run; its descriptor set is reused once the batch has run.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="parameters">The parameters.</param>
    /// <param name="width">The threads across.</param>
    /// <param name="height">The threads down.</param>
    /// <param name="views">The images, in the order of the bindings.</param>
    public void Run(
        in VulkanBatch batch,
        in TParameters parameters,
        int width,
        int height,
        params ReadOnlySpan<VkImageView> views
    )
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(views.Length, _bindings.Length);
        VkDescriptorSet set = _sets.Rent();
        batch.Then(_sets, set);
        VkDeviceApi api = _engine.Api;
        VkCommandBuffer commands = batch.Commands;
        Bind(set, views);
        api.vkCmdBindPipeline(commands, VkPipelineBindPoint.Compute, _pipeline);
        api.vkCmdBindDescriptorSets(commands, VkPipelineBindPoint.Compute, _layout, 0, set);

        // SAFETY: the parameters are pinned while the call copies them, and the layout's range is their size.
        unsafe
        {
            fixed (TParameters* values = &parameters)
            {
                api.vkCmdPushConstants(
                    commands,
                    _layout,
                    VkShaderStageFlags.Compute,
                    0,
                    (uint)sizeof(TParameters),
                    values
                );
            }
        }

        api.vkCmdDispatch(commands, (uint)((width + 7) / 8), (uint)((height + 7) / 8), 1);
    }

    private static VkDescriptorSetLayout CreateSetLayout(
        VkDeviceApi api,
        ReadOnlySpan<VkDescriptorType> bindings
    )
    {
        Span<VkDescriptorSetLayoutBinding> layout =
            stackalloc VkDescriptorSetLayoutBinding[bindings.Length];
        for (int i = 0; i < bindings.Length; i++)
        {
            layout[i] = new VkDescriptorSetLayoutBinding
            {
                binding = (uint)i,
                descriptorType = bindings[i],
                descriptorCount = 1,
                stageFlags = VkShaderStageFlags.Compute,
            };
        }

        // SAFETY: the bindings are pinned for the call, and as many as stated.
        unsafe
        {
            fixed (VkDescriptorSetLayoutBinding* first = layout)
            {
                VkDescriptorSetLayoutCreateInfo info = new()
                {
                    bindingCount = (uint)layout.Length,
                    pBindings = first,
                };
                api.vkCreateDescriptorSetLayout(in info, out VkDescriptorSetLayout created)
                    .CheckResult();
                return created;
            }
        }
    }

    private static VkPipeline CreatePipeline(
        VkDeviceApi api,
        VkPipelineLayout layout,
        ReadOnlySpan<byte> spirv
    )
    {
        // SAFETY: no allocator is given, and the entry point's name is a constant of the assembly.
        unsafe
        {
            api.vkCreateShaderModule(spirv, allocator: null, out VkShaderModule module)
                .CheckResult();
            VkUtf8ReadOnlyString entry = "main"u8;
            VkComputePipelineCreateInfo info = new()
            {
                stage = new VkPipelineShaderStageCreateInfo
                {
                    stage = VkShaderStageFlags.Compute,
                    module = module,
                    pName = entry,
                },
                layout = layout,
            };
            VkPipeline pipeline;
            VkResult result = api.vkCreateComputePipelines(VkPipelineCache.Null, info, &pipeline);
            api.vkDestroyShaderModule(module);
            result.CheckResult();
            return pipeline;
        }
    }

    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "The resource is part of the loaded assembly; reading it is a copy in memory."
    )]
    private static byte[] Resource(string name)
    {
        using Stream stream = typeof(VulkanEngine).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The kernel {name} is not in the assembly.");
        byte[] spirv = new byte[stream.Length];
        stream.ReadExactly(spirv);
        return spirv;
    }

    private void Bind(VkDescriptorSet set, ReadOnlySpan<VkImageView> views)
    {
        // SAFETY: the images and writes are as many as the bindings, on the stack, and outlive the call.
        unsafe
        {
            VkDescriptorImageInfo* images = stackalloc VkDescriptorImageInfo[views.Length];
            Span<VkWriteDescriptorSet> writes = stackalloc VkWriteDescriptorSet[views.Length];
            for (int i = 0; i < views.Length; i++)
            {
                images[i] = new VkDescriptorImageInfo
                {
                    sampler =
                        _bindings[i] == VkDescriptorType.CombinedImageSampler
                            ? _engine.Sampler
                            : VkSampler.Null,
                    imageView = views[i],
                    imageLayout = VkImageLayout.General,
                };
                writes[i] = new VkWriteDescriptorSet
                {
                    dstSet = set,
                    dstBinding = (uint)i,
                    descriptorCount = 1,
                    descriptorType = _bindings[i],
                    pImageInfo = &images[i],
                };
            }

            _engine.Api.vkUpdateDescriptorSets(writes);
        }
    }
}
