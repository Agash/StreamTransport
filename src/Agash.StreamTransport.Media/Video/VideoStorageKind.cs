using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>Where a frame's pixels live; a closed set, matched by <see cref="VideoStorage"/>.</summary>
public enum VideoStorageKind
{
    /// <summary>CPU memory: <see cref="CpuImage"/>.</summary>
    Cpu,

    /// <summary>A Direct3D 12 resource: <see cref="D3D12Image"/>.</summary>
    D3D12,

    /// <summary>A Direct3D 11 texture: <see cref="D3D11Image"/>.</summary>
    D3D11,

    /// <summary>An IOSurface: <see cref="IOSurfaceImage"/>.</summary>
    IOSurface,

    /// <summary>A Linux DMA-BUF: <see cref="DmaBufImage"/>.</summary>
    DmaBuf,
}
