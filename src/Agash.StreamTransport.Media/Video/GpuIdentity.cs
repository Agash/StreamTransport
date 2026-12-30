using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// Which GPU a surface lives on. A surface is only usable on its own GPU, and pipelines are checked
/// against this before the first frame.
/// </summary>
/// <param name="Kind">How the GPU is named.</param>
/// <param name="Value">The identifier.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct GpuIdentity(GpuIdentityKind Kind, ulong Value)
{
    /// <summary>A DXGI adapter.</summary>
    /// <param name="luid">The adapter LUID, low part in the low 32 bits.</param>
    /// <returns>The identity.</returns>
    public static GpuIdentity FromAdapterLuid(ulong luid) =>
        new(GpuIdentityKind.DxgiAdapterLuid, luid);

    /// <summary>A DRM device.</summary>
    /// <param name="deviceNumber">Its <c>dev_t</c>.</param>
    /// <returns>The identity.</returns>
    public static GpuIdentity FromDrmDevice(ulong deviceNumber) =>
        new(GpuIdentityKind.DrmDevice, deviceNumber);

    /// <summary>A Metal device.</summary>
    /// <param name="registryId">Its <c>registryID</c>.</param>
    /// <returns>The identity.</returns>
    public static GpuIdentity FromMetalRegistryId(ulong registryId) =>
        new(GpuIdentityKind.MetalRegistryId, registryId);
}
