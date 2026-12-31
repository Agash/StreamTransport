#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A Direct3D 11 texture (Windows).</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct D3D11Image
{
    /// <summary>Initializes a new instance of the <see cref="D3D11Image"/> struct: a Direct3D 11 texture.</summary>
    /// <param name="texture">The ID3D11Texture2D, borrowed.</param>
    /// <param name="subresource">The array slice or subresource the frame is in.</param>
    /// <param name="adapter">The adapter the texture lives on.</param>
    /// <param name="sync">How to wait for the producer.</param>
    /// <safety>
    /// <paramref name="texture"/> is an ID3D11Texture2D, alive as long as the frame that carries it.
    /// </safety>
    public unsafe D3D11Image(
        nint texture,
        int subresource,
        GpuIdentity adapter,
        D3D11Sync sync = default
    )
    {
        Texture = texture;
        Subresource = subresource;
        Adapter = adapter;
        Sync = sync;
    }

    /// <summary>Gets the ID3D11Texture2D, borrowed.</summary>
    public nint Texture { get; }

    /// <summary>Gets the array slice or subresource the frame is in.</summary>
    public int Subresource { get; }

    /// <summary>Gets the adapter the texture lives on.</summary>
    public GpuIdentity Adapter { get; }

    /// <summary>Gets how to wait for the producer.</summary>
    public D3D11Sync Sync { get; }
}
