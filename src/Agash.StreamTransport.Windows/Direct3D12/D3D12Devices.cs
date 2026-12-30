using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>Opens GPUs, and Direct3D 12 devices on them.</summary>
internal static class D3D12Devices
{
    /// <summary>A device on an adapter, or on the system's default GPU.</summary>
    /// <param name="adapter">The adapter, by its DXGI LUID; null for the default.</param>
    /// <returns>The device, owned by the caller.</returns>
    /// <exception cref="ArgumentException">The identity names no DXGI adapter.</exception>
    public static ComPtr<ID3D12Device> Create(GpuIdentity? adapter)
    {
        using ComPtr<IDXGIAdapter> found = adapter is { } identity ? Adapter(identity) : default;
        Guid id = ComPtr<ID3D12Device>.Id;
        ID3D12Device* device;

        // SAFETY: no adapter asks for the default one, and the call returns the device with a reference.
        unsafe
        {
            NativeMethods
                .D3D12CreateDevice(
                    found.Pointer,
                    D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0,
                    &id,
                    (void**)&device
                )
                .ThrowIfFailed();
            return new ComPtr<ID3D12Device>(device);
        }
    }

    /// <summary>An adapter.</summary>
    /// <param name="identity">The adapter, by its DXGI LUID.</param>
    /// <returns>The adapter, owned by the caller.</returns>
    /// <exception cref="ArgumentException">The identity names no DXGI adapter.</exception>
    public static ComPtr<IDXGIAdapter> Adapter(GpuIdentity identity)
    {
        if (identity.Kind != GpuIdentityKind.DxgiAdapterLuid)
        {
            throw new ArgumentException($"{identity} is not a DXGI adapter.", nameof(identity));
        }

        Guid id = ComPtr<IDXGIFactory4>.Id;
        LUID luid = new()
        {
            LowPart = (uint)identity.Value,
            HighPart = (int)(identity.Value >> 32),
        };

        // SAFETY: both calls return their object with a reference.
        unsafe
        {
            IDXGIFactory4* created;
            NativeMethods.CreateDXGIFactory2(0, &id, (void**)&created).ThrowIfFailed();
            using ComPtr<IDXGIFactory4> factory = new(created);
            IDXGIAdapter* adapter;
            factory.Object.EnumAdapterByLuid(luid, ComPtr<IDXGIAdapter>.Id, (void**)&adapter);
            return new ComPtr<IDXGIAdapter>(adapter);
        }
    }
}
