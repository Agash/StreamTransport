using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>
/// Output textures of one format and size, reused once no frame holds them. It holds its engine until it
/// is disposed and every texture it handed out has come back, since frames in its textures carry the
/// engine's fence.
/// </summary>
/// <param name="engine">The engine the textures are made on.</param>
/// <param name="format">Their format.</param>
/// <param name="width">Their width.</param>
/// <param name="height">Their height.</param>
/// <param name="shaderWritten">Whether shaders write them; copies only need them as copy targets.</param>
/// <param name="bridge">
/// A Direct3D 11 device the textures are shared into, for a consumer that reads them there; null for
/// none. A texture comes back once its frame is released, but the consumer's reads on that device may
/// still be queued: the device's context signals a fence then, and the engine's queue waits for it
/// before writing the texture again.
/// </param>
internal sealed class D3D12TexturePool(
    D3D12Engine engine,
    DXGI_FORMAT format,
    int width,
    int height,
    bool shaderWritten = true,
    D3D11Bridge? bridge = null
) : IDisposable
{
    private readonly D3D12Engine _engine = engine.Hold();
    private readonly Stack<PooledTexture> _free = new();
    private readonly Lock _gate = new();
    private readonly (ComPtr<ID3D11Fence> Fence, ComPtr<ID3D12Fence> Opened) _released =
        bridge?.CreateFence(engine.Device) ?? default;
    private ulong _releases;
    private int _outstanding;
    private bool _disposed;

    /// <summary>Whether the pool's textures have a format and size.</summary>
    /// <param name="wantedFormat">The format.</param>
    /// <param name="size">The size.</param>
    /// <returns>Whether they do.</returns>
    public bool Fits(DXGI_FORMAT wantedFormat, VideoSize size) =>
        format == wantedFormat && width == size.Width && height == size.Height;

    /// <summary>A texture for a new frame.</summary>
    /// <returns>The texture, held once by the caller.</returns>
    public PooledTexture Rent()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _outstanding++;
            if (_free.TryPop(out PooledTexture? texture))
            {
                texture.Take();
                if (texture.ReleasedAt != 0)
                {
                    // SAFETY: the pool holds the fence.
                    _engine.WaitForProducer(
                        unsafe(
                            new D3D12Sync(
                                fence: _released.Opened.Address,
                                value: texture.ReleasedAt
                            )
                        )
                    );
                }

                return texture;
            }
        }

        try
        {
            return Create();
        }
        catch
        {
            lock (_gate)
            {
                _outstanding--;
            }

            throw;
        }
    }

    /// <summary>Takes a texture back, once its last holder let go.</summary>
    /// <param name="texture">The texture.</param>
    public void Return(PooledTexture texture)
    {
        bool last;
        lock (_gate)
        {
            // Under the lock: a fence's values only go up, so returns signal in the order they count.
            if (bridge is not null)
            {
                texture.ReleasedAt = ++_releases;
                bridge.Signal(_released.Fence, texture.ReleasedAt);
            }

            _outstanding--;
            if (!_disposed)
            {
                _free.Push(texture);
                return;
            }

            last = _outstanding == 0;
        }

        texture.Destroy();
        if (last)
        {
            ReleaseFences();
            _engine.Dispose();
        }
    }

    /// <summary>Destroys the free textures; those still held are destroyed when released.</summary>
    public void Dispose()
    {
        bool last;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            while (_free.TryPop(out PooledTexture? texture))
            {
                texture.Destroy();
            }

            last = _outstanding == 0;
        }

        if (last)
        {
            ReleaseFences();
            _engine.Dispose();
        }
    }

    // Frames are delivered in COMMON. NV12 is written in place through views of its two planes where the device
    // stores to NV12; elsewhere through R8 and R8G8 planes, which stay in the UAV state, and copied in. RGB is
    // written directly.
    private PooledTexture Create()
    {
        D3D12Memory memory = _engine.Memory;
        bool throughPlanes = format == DXGI_FORMAT.DXGI_FORMAT_NV12 && !memory.StoresNv12;
        ComPtr<ID3D12Resource> texture = default;
        ComPtr<ID3D12Resource> luma = default;
        ComPtr<ID3D12Resource> chroma = default;
        try
        {
            texture = memory.CreateTexture(
                format,
                width,
                height,
                shaderWritten && !throughPlanes,
                shared: bridge is not null
            );
            if (throughPlanes)
            {
                luma = Plane(DXGI_FORMAT.DXGI_FORMAT_R8_UNORM, width, height);
                chroma = Plane(DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM, width / 2, height / 2);
            }

            return new PooledTexture(this)
            {
                Texture = texture,
                Luma = luma,
                Chroma = chroma,
                Shared = bridge?.OpenTexture(_engine.Device, texture) ?? default,
            };
        }
        catch
        {
            texture.Dispose();
            luma.Dispose();
            chroma.Dispose();
            throw;
        }

        ComPtr<ID3D12Resource> Plane(DXGI_FORMAT plane, int planeWidth, int planeHeight) =>
            memory.CreateTexture(
                plane,
                planeWidth,
                planeHeight,
                unorderedAccess: true,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS
            );
    }

    private void ReleaseFences()
    {
        _released.Fence.Dispose();
        _released.Opened.Dispose();
    }
}
