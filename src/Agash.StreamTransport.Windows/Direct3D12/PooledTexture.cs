using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>
/// An output texture of a processor, with the intermediate planes the shader writes it through. It is
/// counted: the processor holds it while making a frame, and each lease on the frame holds it again. It
/// goes back to its pool when the last holder lets go, and is destroyed then if the pool is gone.
/// </summary>
/// <param name="pool">The pool it goes back to.</param>
internal sealed class PooledTexture(D3D12TexturePool pool)
{
    private int _holders = 1;

    /// <summary>Gets or initializes the texture frames are delivered in.</summary>
    public required ComPtr<ID3D12Resource> Texture { get; init; }

    /// <summary>Gets or initializes the luma plane the shader writes, for NV12 the device does not store to; none otherwise.</summary>
    public ComPtr<ID3D12Resource> Luma { get; init; }

    /// <summary>Gets or initializes the chroma plane the shader writes, for NV12 the device does not store to; none otherwise.</summary>
    public ComPtr<ID3D12Resource> Chroma { get; init; }

    /// <summary>Gets or initializes the texture opened on the pool's Direct3D 11 bridge; none without one.</summary>
    public ComPtr<ID3D11Texture2D> Shared { get; init; }

    /// <summary>
    /// Gets or sets the value of the pool's release fence that the bridge's context signals once the reads recorded
    /// there before this texture came back have run; zero before its first return.
    /// </summary>
    public ulong ReleasedAt { get; set; }

    /// <summary>Adds a holder.</summary>
    public void Hold() => Interlocked.Increment(ref _holders);

    /// <summary>Lets go; the last holder returns the texture to its pool.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _holders) == 0)
        {
            pool.Return(this);
        }
    }

    /// <summary>Takes a free texture for a new frame, held once.</summary>
    public void Take() => Volatile.Write(ref _holders, 1);

    /// <summary>Destroys the textures.</summary>
    public void Destroy()
    {
        Shared.Dispose();
        Texture.Dispose();
        Luma.Dispose();
        Chroma.Dispose();
    }
}
