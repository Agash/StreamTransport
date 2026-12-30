using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// Where a frame's pixels are: one of <see cref="CpuImage"/>, <see cref="D3D12Image"/>, <see cref="D3D11Image"/>,
/// <see cref="IOSurfaceImage"/> or <see cref="DmaBufImage"/>. A closed union: every <see langword="switch"/> over
/// it must handle each case, so adding a storage breaks the build wherever one is missed. Matching
/// does not box.
/// </summary>
[StructLayout(LayoutKind.Auto)]
[Union]
[SuppressMessage(
    "Usage",
    "CA2225",
    Justification = "The constructors taking an image do the same."
)]
public readonly struct VideoStorage : IUnion, IEquatable<VideoStorage>
{
    private readonly CpuImage _cpu;
    private readonly D3D12Image _d3d12;
    private readonly D3D11Image _d3d11;
    private readonly IOSurfaceImage _ioSurface;
    private readonly DmaBufImage _dmaBuf;

    /// <summary>Initializes a new instance of the <see cref="VideoStorage"/> struct: CPU storage.</summary>
    /// <param name="image">The layout.</param>
    public VideoStorage(CpuImage image)
    {
        Kind = VideoStorageKind.Cpu;
        _cpu = image;
    }

    /// <summary>Initializes a new instance of the <see cref="VideoStorage"/> struct: direct3D 12 storage.</summary>
    /// <param name="image">The resource.</param>
    public VideoStorage(D3D12Image image)
    {
        Kind = VideoStorageKind.D3D12;
        _d3d12 = image;
    }

    /// <summary>Initializes a new instance of the <see cref="VideoStorage"/> struct: direct3D 11 storage.</summary>
    /// <param name="image">The texture.</param>
    public VideoStorage(D3D11Image image)
    {
        Kind = VideoStorageKind.D3D11;
        _d3d11 = image;
    }

    /// <summary>Initializes a new instance of the <see cref="VideoStorage"/> struct: IOSurface storage.</summary>
    /// <param name="image">The surface.</param>
    public VideoStorage(IOSurfaceImage image)
    {
        Kind = VideoStorageKind.IOSurface;
        _ioSurface = image;
    }

    /// <summary>Initializes a new instance of the <see cref="VideoStorage"/> struct: DMA-BUF storage.</summary>
    /// <param name="image">The buffer.</param>
    public VideoStorage(DmaBufImage image)
    {
        Kind = VideoStorageKind.DmaBuf;
        _dmaBuf = image;
    }

    /// <summary>Gets which case this is.</summary>
    public VideoStorageKind Kind { get; }

    /// <summary>Gets the GPU the pixels are on; null for CPU memory.</summary>
    public GpuIdentity? Device =>
        Kind switch
        {
            VideoStorageKind.D3D12 => _d3d12.Adapter,
            VideoStorageKind.D3D11 => _d3d11.Adapter,
            VideoStorageKind.IOSurface => _ioSurface.Device,
            VideoStorageKind.DmaBuf => _dmaBuf.Device,
            _ => null,
        };

    /// <summary>Gets the case as an object, which boxes it; a <see langword="switch"/> over the storage does not.</summary>
    public object? Value =>
        Kind switch
        {
            VideoStorageKind.Cpu => _cpu,
            VideoStorageKind.D3D12 => _d3d12,
            VideoStorageKind.D3D11 => _d3d11,
            VideoStorageKind.IOSurface => _ioSurface,
            _ => _dmaBuf,
        };

    /// <summary>CPU storage.</summary>
    /// <param name="image">The layout.</param>
    public static implicit operator VideoStorage(CpuImage image) => new(image);

    /// <summary>Direct3D 12 storage.</summary>
    /// <param name="image">The resource.</param>
    public static implicit operator VideoStorage(D3D12Image image) => new(image);

    /// <summary>Direct3D 11 storage.</summary>
    /// <param name="image">The texture.</param>
    public static implicit operator VideoStorage(D3D11Image image) => new(image);

    /// <summary>IOSurface storage.</summary>
    /// <param name="image">The surface.</param>
    public static implicit operator VideoStorage(IOSurfaceImage image) => new(image);

    /// <summary>DMA-BUF storage.</summary>
    /// <param name="image">The buffer.</param>
    public static implicit operator VideoStorage(DmaBufImage image) => new(image);

    /// <summary>Whether two storages are the same.</summary>
    /// <param name="left">One storage.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether they are equal.</returns>
    public static bool operator ==(VideoStorage left, VideoStorage right) => left.Equals(right);

    /// <summary>Whether two storages differ.</summary>
    /// <param name="left">One storage.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether they differ.</returns>
    public static bool operator !=(VideoStorage left, VideoStorage right) => !left.Equals(right);

    /// <summary>The CPU case.</summary>
    /// <param name="value">The image, when this is one.</param>
    /// <returns>Whether it is.</returns>
    public bool TryGetValue(out CpuImage value)
    {
        value = _cpu;
        return Kind == VideoStorageKind.Cpu;
    }

    /// <summary>The Direct3D 12 resource, when that is the storage.</summary>
    /// <param name="value">The resource.</param>
    /// <returns>Whether the storage is Direct3D 12.</returns>
    public bool TryGetValue(out D3D12Image value)
    {
        value = _d3d12;
        return Kind == VideoStorageKind.D3D12;
    }

    /// <summary>The Direct3D 11 case.</summary>
    /// <param name="value">The image, when this is one.</param>
    /// <returns>Whether it is.</returns>
    public bool TryGetValue(out D3D11Image value)
    {
        value = _d3d11;
        return Kind == VideoStorageKind.D3D11;
    }

    /// <summary>The IOSurface case.</summary>
    /// <param name="value">The image, when this is one.</param>
    /// <returns>Whether it is.</returns>
    public bool TryGetValue(out IOSurfaceImage value)
    {
        value = _ioSurface;
        return Kind == VideoStorageKind.IOSurface;
    }

    /// <summary>The DMA-BUF case.</summary>
    /// <param name="value">The image, when this is one.</param>
    /// <returns>Whether it is.</returns>
    public bool TryGetValue(out DmaBufImage value)
    {
        value = _dmaBuf;
        return Kind == VideoStorageKind.DmaBuf;
    }

    /// <inheritdoc/>
    public bool Equals(VideoStorage other) =>
        Kind == other.Kind
        && Kind switch
        {
            VideoStorageKind.Cpu => _cpu == other._cpu,
            VideoStorageKind.D3D12 => _d3d12 == other._d3d12,
            VideoStorageKind.D3D11 => _d3d11 == other._d3d11,
            VideoStorageKind.IOSurface => _ioSurface == other._ioSurface,
            _ => _dmaBuf == other._dmaBuf,
        };

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) =>
        obj is VideoStorage other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        Kind switch
        {
            VideoStorageKind.Cpu => _cpu.GetHashCode(),
            VideoStorageKind.D3D12 => _d3d12.GetHashCode(),
            VideoStorageKind.D3D11 => _d3d11.GetHashCode(),
            VideoStorageKind.IOSurface => _ioSurface.GetHashCode(),
            _ => _dmaBuf.GetHashCode(),
        };
}
