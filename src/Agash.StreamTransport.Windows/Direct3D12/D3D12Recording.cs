using Agash.StreamTransport.Windows.Native;
using static Agash.StreamTransport.Windows.Native.D3D12_RESOURCE_BARRIER_TYPE;
using static Agash.StreamTransport.Windows.Native.D3D12_TEXTURE_COPY_TYPE;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>The commands of an engine's next submission, while they are recorded.</summary>
/// <param name="list">The open command list.</param>
internal readonly ref struct D3D12Recording(ComPtr<ID3D12GraphicsCommandList> list)
{
    private const uint AllSubresources = 0xFFFF_FFFF;

    /// <summary>Gets the command list, borrowed.</summary>
    public ComPtr<ID3D12GraphicsCommandList> List => list;

    /// <summary>Takes a whole resource from one state to another.</summary>
    /// <param name="resource">The resource.</param>
    /// <param name="before">Its state now.</param>
    /// <param name="after">The state it goes to.</param>
    public void Transition(
        ComPtr<ID3D12Resource> resource,
        D3D12_RESOURCE_STATES before,
        D3D12_RESOURCE_STATES after
    )
    {
        D3D12_RESOURCE_BARRIER barrier = new()
        {
            Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
            Transition = new D3D12_RESOURCE_TRANSITION_BARRIER
            {
                pResource = resource.Pointer,
                Subresource = AllSubresources,
                StateBefore = before,
                StateAfter = after,
            },
        };

        // SAFETY: the list copies the one barrier it is given.
        unsafe
        {
            list.Object.ResourceBarrier(1, &barrier);
        }
    }

    /// <summary>Copies one subresource to another.</summary>
    /// <param name="destination">The texture copied into.</param>
    /// <param name="destinationSubresource">The subresource of <paramref name="destination"/>.</param>
    /// <param name="source">The texture copied from.</param>
    /// <param name="sourceSubresource">The subresource of <paramref name="source"/>.</param>
    public void Copy(
        ComPtr<ID3D12Resource> destination,
        uint destinationSubresource,
        ComPtr<ID3D12Resource> source,
        uint sourceSubresource
    ) => Copy(Part(destination, destinationSubresource), Part(source, sourceSubresource));

    /// <summary>Copies a texture's subresource into a buffer.</summary>
    /// <param name="texture">The texture, readable by copies.</param>
    /// <param name="subresource">The subresource.</param>
    /// <param name="buffer">The buffer.</param>
    /// <param name="footprint">Where the subresource goes in it.</param>
    public void CopyToBuffer(
        ComPtr<ID3D12Resource> texture,
        uint subresource,
        ComPtr<ID3D12Resource> buffer,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint
    ) => Copy(Part(buffer, footprint), Part(texture, subresource));

    /// <summary>Copies a buffer into a texture's subresource.</summary>
    /// <param name="texture">The texture, in the copy-destination state.</param>
    /// <param name="subresource">The subresource.</param>
    /// <param name="buffer">The buffer.</param>
    /// <param name="footprint">Where the subresource lies in it.</param>
    public void CopyFromBuffer(
        ComPtr<ID3D12Resource> texture,
        uint subresource,
        ComPtr<ID3D12Resource> buffer,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint
    ) => Copy(Part(texture, subresource), Part(buffer, footprint));

    private static D3D12_TEXTURE_COPY_LOCATION Part(
        ComPtr<ID3D12Resource> texture,
        uint subresource
    )
    {
        D3D12_TEXTURE_COPY_LOCATION location = new()
        {
            pResource = texture.Pointer,
            Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
            SubresourceIndex = subresource,
        };
        return location;
    }

    private static D3D12_TEXTURE_COPY_LOCATION Part(
        ComPtr<ID3D12Resource> buffer,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint
    )
    {
        D3D12_TEXTURE_COPY_LOCATION location = new()
        {
            pResource = buffer.Pointer,
            Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
            PlacedFootprint = footprint,
        };
        return location;
    }

    private void Copy(D3D12_TEXTURE_COPY_LOCATION to, D3D12_TEXTURE_COPY_LOCATION from)
    {
        // SAFETY: the list copies both locations, and no box copies everything.
        unsafe
        {
            list.Object.CopyTextureRegion(&to, 0, 0, 0, &from, pSrcBox: null);
        }
    }
}
