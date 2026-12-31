#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A Direct3D 12 texture (Windows): a 2D resource with one mip level.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct D3D12Image
{
    /// <summary>Initializes a new instance of the <see cref="D3D12Image"/> struct: a Direct3D 12 texture.</summary>
    /// <param name="resource">The ID3D12Resource, borrowed, in D3D12_RESOURCE_STATE_COMMON.</param>
    /// <param name="subresource">The array slice the frame is in; zero for a single texture.</param>
    /// <param name="adapter">The adapter the resource lives on.</param>
    /// <param name="sync">How to wait for the producer.</param>
    /// <safety>
    /// <paramref name="resource"/> is an ID3D12Resource, alive as long as the frame that carries it.
    /// </safety>
    public unsafe D3D12Image(
        nint resource,
        int subresource,
        GpuIdentity adapter,
        D3D12Sync sync = default
    )
    {
        Resource = resource;
        Subresource = subresource;
        Adapter = adapter;
        Sync = sync;
    }

    /// <summary>Gets the ID3D12Resource, borrowed, in D3D12_RESOURCE_STATE_COMMON.</summary>
    public nint Resource { get; }

    /// <summary>Gets the array slice the frame is in; zero for a single texture.</summary>
    public int Subresource { get; }

    /// <summary>Gets the adapter the resource lives on.</summary>
    public GpuIdentity Adapter { get; }

    /// <summary>Gets how to wait for the producer.</summary>
    public D3D12Sync Sync { get; }
}
