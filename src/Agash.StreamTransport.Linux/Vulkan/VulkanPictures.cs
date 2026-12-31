#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Win32.SafeHandles;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// Makes pictures on DMA-BUF memory: imported from a producer's buffer, or allocated here and exported for a
/// consumer. A picture is one image whatever its planes, since separate images per plane are only valid for
/// modifiers whose planes stand alone, and importers such as VA-API and Vulkan Video take pictures made of a single
/// DMA-BUF object.
/// </summary>
internal static class VulkanPictures
{
    /// <summary>
    /// Imports a picture of a producer's DMA-BUF, laid out as the producer laid it out. Planes on different
    /// DMA-BUFs are bound disjoint, each to its own memory.
    /// </summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="source">The picture, with one DMA-BUF plane for each of <paramref name="planes"/>.</param>
    /// <param name="planes">Each plane's format and size.</param>
    /// <param name="usage">What the image is used for.</param>
    /// <returns>The planes, which share the image until the last is disposed.</returns>
    public static VulkanImage[] Import(
        VulkanEngine engine,
        in DmaBufImage source,
        ReadOnlySpan<PicturePlane> planes,
        VkImageUsageFlags usage
    )
    {
        bool disjoint = false;
        for (int i = 1; i < planes.Length; i++)
        {
            disjoint |= DmaBufIdentity.Of(source[i].Fd) != DmaBufIdentity.Of(source[0].Fd);
        }

        VkImage image = CreateFor(engine.Api, in source, planes, usage, disjoint);
        var memories = new VkDeviceMemory[disjoint ? planes.Length : 1];
        try
        {
            if (disjoint)
            {
                BindDisjoint(engine, image, in source, memories);
            }
            else
            {
                engine.Api.vkGetImageMemoryRequirements(
                    image,
                    out VkMemoryRequirements requirements
                );
                memories[0] = DmaBufMemory.Import(engine, source[0].Fd, requirements, image);
                engine.Api.vkBindImageMemory(image, memories[0], 0).CheckResult();
            }
        }
        catch
        {
            VulkanPicture.Destroy(engine.Api, image, memories);
            throw;
        }

        VulkanPicture picture = new(engine, image, memories, exported: null, planes.Length);
        var images = new VulkanImage[planes.Length];
        for (int i = 0; i < images.Length; i++)
        {
            images[i] = new VulkanImage(picture, Aspect(planes.Length, i), planes[i], source[i]);
        }

        return images;
    }

    /// <summary>
    /// Allocates a picture in rows and exports it once: every plane names the same DMA-BUF, at the offset the driver
    /// lays the plane at.
    /// </summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="planes">Each plane's format and size.</param>
    /// <param name="usage">What the image is used for.</param>
    /// <returns>The planes, which share the image until the last is disposed.</returns>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The picture closes it with its last plane, and the catch when there is no picture."
    )]
    public static VulkanImage[] Export(
        VulkanEngine engine,
        ReadOnlySpan<PicturePlane> planes,
        VkImageUsageFlags usage
    )
    {
        VkDeviceApi api = engine.Api;
        VkImage image = CreateLinear(api, planes, usage);
        VkDeviceMemory memory = VkDeviceMemory.Null;
        SafeFileHandle? exported = null;
        VulkanPicture picture;
        try
        {
            api.vkGetImageMemoryRequirements(image, out VkMemoryRequirements requirements);
            memory = DmaBufMemory.Allocate(engine, requirements, image);
            api.vkBindImageMemory(image, memory, 0).CheckResult();
            exported = DmaBufMemory.Export(engine, memory);
            picture = new VulkanPicture(engine, image, [memory], exported, planes.Length);
        }
        catch
        {
            exported?.Dispose();
            VulkanPicture.Destroy(api, image, [memory]);
            throw;
        }

        // The planes name the descriptor by its number, and the picture keeps it open while any of them lives.
        int fd = (int)exported.DangerousGetHandle();
        var images = new VulkanImage[planes.Length];
        for (int i = 0; i < images.Length; i++)
        {
            VkSubresourceLayout layout = LayoutOf(api, image, MemoryPlane(i));
            images[i] = new VulkanImage(
                picture,
                Aspect(planes.Length, i),
                planes[i],
                new DmaBufPlane(fd, (int)layout.offset, (int)layout.rowPitch)
            );
        }

        return images;
    }

    /// <summary>An exported picture as frame storage.</summary>
    /// <param name="planes">Its planes.</param>
    /// <param name="format">Its pixel format.</param>
    /// <param name="device">The GPU it is on.</param>
    /// <param name="ready">The sync point its contents are ready at, when it has one.</param>
    /// <returns>The storage.</returns>
    public static DmaBufImage Describe(
        ReadOnlySpan<VulkanImage> planes,
        PixelFormat format,
        GpuIdentity device,
        DrmSyncTimeline? ready = null
    )
    {
        Span<DmaBufPlane> places = stackalloc DmaBufPlane[planes.Length];
        for (int i = 0; i < places.Length; i++)
        {
            places[i] = planes[i].Plane;
        }

        return new DmaBufImage(
            places,
            DrmFourcc.Of(format),
            VulkanEngine.LinearModifier,
            device,
            ready
        );
    }

    // Each plane of a disjoint image on the DMA-BUF its producer put it on.
    private static void BindDisjoint(
        VulkanEngine engine,
        VkImage image,
        in DmaBufImage source,
        Span<VkDeviceMemory> memories
    )
    {
        // SAFETY: every pointer is to a structure on the stack that outlives the call it is given to, and the
        // bindings are as many as stated.
        unsafe
        {
            VkBindImagePlaneMemoryInfo* planes =
                stackalloc VkBindImagePlaneMemoryInfo[memories.Length];
            Span<VkBindImageMemoryInfo> binds = stackalloc VkBindImageMemoryInfo[memories.Length];
            for (int i = 0; i < memories.Length; i++)
            {
                VkImagePlaneMemoryRequirementsInfo plane = new() { planeAspect = MemoryPlane(i) };
                VkImageMemoryRequirementsInfo2 info = new() { pNext = &plane, image = image };
                VkMemoryRequirements2 requirements = new();
                engine.Api.vkGetImageMemoryRequirements2(&info, &requirements);
                memories[i] = DmaBufMemory.Import(
                    engine,
                    source[i].Fd,
                    requirements.memoryRequirements,
                    dedicated: VkImage.Null
                );
                planes[i] = new VkBindImagePlaneMemoryInfo { planeAspect = MemoryPlane(i) };
                binds[i] = new VkBindImageMemoryInfo
                {
                    pNext = &planes[i],
                    image = image,
                    memory = memories[i],
                };
            }

            engine.Api.vkBindImageMemory2(binds).CheckResult();
        }
    }

    // An image with the layout a producer gave its DMA-BUF.
    private static VkImage CreateFor(
        VkDeviceApi api,
        in DmaBufImage source,
        ReadOnlySpan<PicturePlane> planes,
        VkImageUsageFlags usage,
        bool disjoint
    )
    {
        Span<VkSubresourceLayout> layouts = stackalloc VkSubresourceLayout[planes.Length];
        for (int i = 0; i < planes.Length; i++)
        {
            layouts[i] = new VkSubresourceLayout
            {
                offset = (ulong)source[i].Offset,
                rowPitch = (ulong)source[i].Stride,
            };
        }

        // SAFETY: the layouts are pinned and the structure is a local, and both outlive the call.
        unsafe
        {
            fixed (VkSubresourceLayout* first = layouts)
            {
                VkImageDrmFormatModifierExplicitCreateInfoEXT modifier = new()
                {
                    drmFormatModifier = source.Modifier,
                    drmFormatModifierPlaneCount = (uint)planes.Length,
                    pPlaneLayouts = first,
                };
                return Create(api, &modifier, planes, usage, disjoint);
            }
        }
    }

    // An image in rows, laid out as the driver likes.
    private static VkImage CreateLinear(
        VkDeviceApi api,
        ReadOnlySpan<PicturePlane> planes,
        VkImageUsageFlags usage
    )
    {
        // SAFETY: the modifier and the structure are locals that outlive the call.
        unsafe
        {
            ulong linear = VulkanEngine.LinearModifier;
            VkImageDrmFormatModifierListCreateInfoEXT modifiers = new()
            {
                drmFormatModifierCount = 1,
                pDrmFormatModifiers = &linear,
            };
            return Create(api, &modifiers, planes, usage, disjoint: false);
        }
    }

    /// <safety>
    /// <paramref name="modifier"/> is a structure that may extend an image's description, valid for the call.
    /// </safety>
    private static unsafe VkImage Create(
        VkDeviceApi api,
        void* modifier,
        ReadOnlySpan<PicturePlane> planes,
        VkImageUsageFlags usage,
        bool disjoint
    )
    {
        VkFormat format = planes.Length == 1 ? planes[0].Format : MultiPlanar(planes);
        Span<VkFormat> views = stackalloc VkFormat[planes.Length + 1];
        views[0] = format;
        VkImageCreateFlags flags = VkImageCreateFlags.MutableFormat;
        if (planes.Length > 1)
        {
            // Each plane takes views in its own format, for storage writes the multi-planar format itself does not
            // support.
            for (int i = 0; i < planes.Length; i++)
            {
                views[i + 1] = planes[i].Format;
            }

            flags |=
                VkImageCreateFlags.ExtendedUsage
                | (disjoint ? VkImageCreateFlags.Disjoint : VkImageCreateFlags.None);
        }
        else if (SwappedRedBlue(format) is { } swapped)
        {
            views[1] = swapped;
        }
        else
        {
            views = views[..1];
        }

        // SAFETY: the formats are pinned and the structures are locals, and all outlive the call; the caller vouches
        // for the modifier.
        unsafe
        {
            fixed (VkFormat* first = views)
            {
                VkExternalMemoryImageCreateInfo external = new()
                {
                    pNext = modifier,
                    handleTypes = VkExternalMemoryHandleTypeFlags.DmaBufEXT,
                };
                VkImageFormatListCreateInfo formats = new()
                {
                    pNext = &external,
                    viewFormatCount = (uint)views.Length,
                    pViewFormats = first,
                };
                VkImageCreateInfo info = new()
                {
                    pNext = &formats,
                    flags = flags,
                    imageType = VkImageType.Image2D,
                    format = format,
                    extent = new VkExtent3D(planes[0].Width, planes[0].Height, 1),
                    mipLevels = 1,
                    arrayLayers = 1,
                    samples = VkSampleCountFlags.Count1,
                    tiling = VkImageTiling.DrmFormatModifierEXT,
                    usage = usage,
                    sharingMode = VkSharingMode.Exclusive,
                    initialLayout = VkImageLayout.Undefined,
                };
                api.vkCreateImage(in info, out VkImage image).CheckResult();
                return image;
            }
        }
    }

    private static VkSubresourceLayout LayoutOf(
        VkDeviceApi api,
        VkImage image,
        VkImageAspectFlags plane
    )
    {
        // SAFETY: the subresource is a local that outlives the call.
        unsafe
        {
            VkImageSubresource subresource = new() { aspectMask = plane };
            api.vkGetImageSubresourceLayout(image, &subresource, out VkSubresourceLayout layout);
            return layout;
        }
    }

    // An 8-bit RGB image also takes a view with red and blue swapped, which is how a BGRA image is written: through
    // an RGBA storage view, since BGRA storage needs a feature not every GPU has.
    private static VkFormat? SwappedRedBlue(VkFormat format) =>
        format switch
        {
            VkFormat.B8G8R8A8Unorm => VkFormat.R8G8B8A8Unorm,
            VkFormat.R8G8B8A8Unorm => VkFormat.B8G8R8A8Unorm,
            _ => null,
        };

    // The multi-planar format whose planes are these: luma, then chroma at half size in both directions.
    private static VkFormat MultiPlanar(ReadOnlySpan<PicturePlane> planes) =>
        planes switch
        {
            [{ Format: VkFormat.R8Unorm }, { Format: VkFormat.R8G8Unorm }] =>
                VkFormat.G8B8R82Plane420Unorm,
            _ => throw new NotSupportedException(
                $"No multi-planar format has the planes {string.Join(", ", planes.ToArray())}."
            ),
        };

    private static VkImageAspectFlags Aspect(int planes, int plane)
    {
        if (planes == 1)
        {
            return VkImageAspectFlags.Color;
        }

        return plane == 0 ? VkImageAspectFlags.Plane0 : VkImageAspectFlags.Plane1;
    }

    private static VkImageAspectFlags MemoryPlane(int plane) =>
        plane == 0 ? VkImageAspectFlags.MemoryPlane0EXT : VkImageAspectFlags.MemoryPlane1EXT;
}
