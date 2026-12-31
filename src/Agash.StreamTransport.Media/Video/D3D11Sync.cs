#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>Synchronisation for a Direct3D 11 texture.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct D3D11Sync
{
    /// <summary>Initializes a new instance of the <see cref="D3D11Sync"/> struct: a texture's synchronisation.</summary>
    /// <param name="kind">The primitive.</param>
    /// <param name="fence">The ID3D11Fence, for <see cref="D3D11SyncKind.Fence"/>.</param>
    /// <param name="value">The keyed mutex key or the fence value.</param>
    /// <safety>
    /// <paramref name="fence"/> is zero or an ID3D11Fence, alive as long as the frame that carries it.
    /// </safety>
    public unsafe D3D11Sync(D3D11SyncKind kind, nint fence = 0, ulong value = 0)
    {
        Kind = kind;
        Fence = fence;
        Value = value;
    }

    /// <summary>Gets the primitive.</summary>
    public D3D11SyncKind Kind { get; }

    /// <summary>Gets the ID3D11Fence, for <see cref="D3D11SyncKind.Fence"/>.</summary>
    public nint Fence { get; }

    /// <summary>Gets the keyed mutex key or the fence value.</summary>
    public ulong Value { get; }
}
