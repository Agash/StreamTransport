using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>How a <see cref="GpuIdentity"/> names its GPU.</summary>
public enum GpuIdentityKind
{
    /// <summary>A DXGI adapter's locally unique identifier (Windows).</summary>
    DxgiAdapterLuid,

    /// <summary>A DRM device's <c>dev_t</c> (Linux).</summary>
    DrmDevice,

    /// <summary>A Metal device's registry ID (macOS).</summary>
    MetalRegistryId,
}
