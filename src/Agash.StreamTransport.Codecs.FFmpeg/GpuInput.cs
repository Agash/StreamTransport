using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// How a backend takes frames of a GPU storage without a copy through memory: each is an encoder input
// of its own, so a backend that takes surfaces another way (DRM PRIME pass-through, V4L2 DMA-BUF queues)
// adds a way here and declares it in its catalogue entry.
internal enum GpuInput
{
    // Direct3D 12 textures, wrapped as the encoder's surfaces.
    D3D12Texture,

    // Direct3D 11 textures on the encoder's device, wrapped as its surfaces.
    D3D11Texture,

    // DMA-BUFs imported as Vulkan images made for the encoder's input.
    VulkanImport,

    // DMA-BUFs mapped into VA-API surfaces.
    VaapiMap,

    // IOSurfaces, wrapped as VideoToolbox pixel buffers.
    IOSurface,
}
