namespace Agash.StreamTransport.Media;

/// <summary>Synchronisation for a Direct3D 11 texture.</summary>
public readonly record struct D3D11Sync
{
    /// <summary>A texture's synchronisation.</summary>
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

    /// <summary>The primitive.</summary>
    public D3D11SyncKind Kind { get; }

    /// <summary>The ID3D11Fence, for <see cref="D3D11SyncKind.Fence"/>.</summary>
    public nint Fence { get; }

    /// <summary>The keyed mutex key or the fence value.</summary>
    public ulong Value { get; }
}
