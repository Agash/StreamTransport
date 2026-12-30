using Agash.StreamTransport.Windows.Native;
using static Agash.StreamTransport.Windows.Native.D3D12_HEAP_FLAGS;
using static Agash.StreamTransport.Windows.Native.D3D12_HEAP_TYPE;
using static Agash.StreamTransport.Windows.Native.D3D12_RESOURCE_DIMENSION;
using static Agash.StreamTransport.Windows.Native.D3D12_RESOURCE_FLAGS;
using static Agash.StreamTransport.Windows.Native.D3D12_RESOURCE_STATES;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>The textures and buffers of a Direct3D 12 device.</summary>
/// <param name="device">The device, borrowed.</param>
internal sealed class D3D12Memory(ComPtr<ID3D12Device> device)
{
    private readonly Lazy<bool> _storesNv12 = new(() =>
        CanStore(device, DXGI_FORMAT.DXGI_FORMAT_NV12)
    );

    /// <summary>
    /// Gets a value indicating whether shaders write NV12 textures in place, through views of their luma and chroma planes,
    /// instead of through separate planes copied in.
    /// </summary>
    public bool StoresNv12 => _storesNv12.Value;

    /// <summary>What a resource is: its format, size and flags.</summary>
    /// <param name="resource">The resource.</param>
    /// <returns>The description.</returns>
    public static D3D12_RESOURCE_DESC Describe(ComPtr<ID3D12Resource> resource) =>
        // SAFETY: the method takes no pointer.
        unsafe(resource.Object.GetDesc());

    /// <summary>Makes a 2D texture with one mip level.</summary>
    /// <param name="format">The format.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="unorderedAccess">Whether shaders write it.</param>
    /// <param name="initial">The state it starts in.</param>
    /// <param name="shared">Whether another device opens it, through a shared handle.</param>
    /// <returns>The texture, owned by the caller.</returns>
    public ComPtr<ID3D12Resource> CreateTexture(
        DXGI_FORMAT format,
        int width,
        int height,
        bool unorderedAccess,
        D3D12_RESOURCE_STATES initial = D3D12_RESOURCE_STATE_COMMON,
        bool shared = false
    )
    {
        // Direct3D 11 opens a shared texture only as a render target, and NV12 only with simultaneous access too
        // (OpenSharedResource1 returns E_INVALIDARG otherwise); simultaneous access also lets the other device
        // read it without a state handoff, the fences ordering the work.
        D3D12_RESOURCE_FLAGS flags =
            (
                unorderedAccess
                    ? D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS
                    : D3D12_RESOURCE_FLAG_NONE
            )
            | (
                shared
                    ? D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
                        | D3D12_RESOURCE_FLAG_ALLOW_SIMULTANEOUS_ACCESS
                    : D3D12_RESOURCE_FLAG_NONE
            );
        return Create(
            D3D12_HEAP_TYPE_DEFAULT,
            shared ? D3D12_HEAP_FLAG_SHARED : D3D12_HEAP_FLAG_NONE,
            new D3D12_RESOURCE_DESC
            {
                Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D,
                Width = (ulong)width,
                Height = (uint)height,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = format,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
                Flags = flags,
            },
            initial
        );
    }

    /// <summary>A buffer the CPU writes and the GPU copies from.</summary>
    /// <param name="size">Its size in bytes.</param>
    /// <returns>The buffer, owned by the caller.</returns>
    public ComPtr<ID3D12Resource> CreateUploadBuffer(ulong size) =>
        CreateBuffer(D3D12_HEAP_TYPE_UPLOAD, size, D3D12_RESOURCE_STATE_GENERIC_READ);

    /// <summary>A buffer the GPU copies into and the CPU reads.</summary>
    /// <param name="size">Its size in bytes.</param>
    /// <returns>The buffer, owned by the caller.</returns>
    public ComPtr<ID3D12Resource> CreateReadbackBuffer(ulong size) =>
        CreateBuffer(D3D12_HEAP_TYPE_READBACK, size, D3D12_RESOURCE_STATE_COPY_DEST);

    /// <summary>How a texture's planes lie in a buffer they are copied to or from.</summary>
    /// <param name="texture">The texture.</param>
    /// <param name="footprints">Each plane's offset and row pitch, filled in.</param>
    /// <param name="rows">Each plane's row count, filled in.</param>
    /// <returns>The bytes the buffer needs.</returns>
    public ulong Footprints(
        ComPtr<ID3D12Resource> texture,
        scoped Span<D3D12_PLACED_SUBRESOURCE_FOOTPRINT> footprints,
        scoped Span<uint> rows
    )
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(rows.Length, footprints.Length);
        D3D12_RESOURCE_DESC description = Describe(texture);
        ulong total;
        fixed (D3D12_PLACED_SUBRESOURCE_FOOTPRINT* placed = footprints)
        fixed (uint* count = rows)
        {
            // SAFETY: both spans have an entry for each plane asked for.
            unsafe
            {
                device.Object.GetCopyableFootprints(
                    &description,
                    0,
                    (uint)footprints.Length,
                    0,
                    placed,
                    count,
                    pRowSizeInBytes: null,
                    &total
                );
            }
        }

        return total;
    }

    // Whether shaders store to a format through a typed view.
    private static bool CanStore(ComPtr<ID3D12Device> device, DXGI_FORMAT format)
    {
        D3D12_FEATURE_DATA_FORMAT_SUPPORT support = new() { Format = format };

        // SAFETY: the structure is the one this feature is asked with, and its size.
        HResult known =
            unsafe(
            device.Object.CheckFeatureSupport(
                D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT,
                &support,
                (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)
            )
        );

        // A format the device does not know cannot be stored to.
        return !known.Failed
            && support.Support2.HasFlag(
                D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE
            );
    }

    private ComPtr<ID3D12Resource> CreateBuffer(
        D3D12_HEAP_TYPE type,
        ulong size,
        D3D12_RESOURCE_STATES state
    ) =>
        Create(
            type,
            D3D12_HEAP_FLAG_NONE,
            new D3D12_RESOURCE_DESC
            {
                Dimension = D3D12_RESOURCE_DIMENSION_BUFFER,
                Width = size,
                Height = 1,
                DepthOrArraySize = 1,
                MipLevels = 1,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
                Layout = D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            },
            state
        );

    private ComPtr<ID3D12Resource> Create(
        D3D12_HEAP_TYPE type,
        D3D12_HEAP_FLAGS flags,
        D3D12_RESOURCE_DESC description,
        D3D12_RESOURCE_STATES state
    )
    {
        D3D12_HEAP_PROPERTIES heap = new() { Type = type };
        ID3D12Resource* created;

        // SAFETY: the descriptions are read during the call, which returns the resource with a reference.
        unsafe
        {
            device.Object.CreateCommittedResource(
                &heap,
                flags,
                &description,
                state,
                pOptimizedClearValue: null,
                ComPtr<ID3D12Resource>.Id,
                (void**)&created
            );
            return new ComPtr<ID3D12Resource>(created);
        }
    }
}
