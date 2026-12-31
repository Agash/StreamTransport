#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Collections.Concurrent;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;
using Microsoft.Win32.SafeHandles;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>
/// A native Direct3D 11 device on a Direct3D 12 device's adapter, which Direct3D 12 resources and fences
/// are shared into: how frames made on Direct3D 12 reach an encoder that runs only on a native Direct3D 11
/// device. NVENC refuses an 11-on-12 device ("no encode device") and AMF takes Direct3D 11 surfaces, so
/// the textures are shared with handles and ordered with a shared fence, as OBS feeds NVENC; the GPU
/// never waits on the CPU.
/// </summary>
/// <remarks>
/// The device is multithread protected: its immediate context is used by the encoder's copies and by the
/// producer's release signals, from their own threads, and Direct3D 11 orders the calls as they are made.
/// One bridge serves each adapter for the process.
/// </remarks>
internal sealed class D3D11Bridge
{
    private const uint GenericAll = 0x10000000;

    private static readonly ConcurrentDictionary<ulong, Lazy<D3D11Bridge>> _bridges = new();
    private readonly ComPtr<ID3D11DeviceContext4> _context;

    private D3D11Bridge(GpuIdentity identity)
    {
        using ComPtr<IDXGIAdapter> adapter = D3D12Devices.Adapter(identity);

        // Video support: FFmpeg's Direct3D 11 device needs the video device and context.
        D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1;
        ID3D11Device* createdDevice;
        ID3D11DeviceContext* createdContext;

        // SAFETY: the call returns the device and its context with a reference each, or neither.
        unsafe
        {
            HResult created = NativeMethods.D3D11CreateDevice(
                adapter.Pointer,
                D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_UNKNOWN,
                Software: null,
                (uint)(
                    D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT
                    | D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT
                ),
                &level,
                1,
                NativeMethods.D3D11_SDK_VERSION,
                &createdDevice,
                pFeatureLevel: null,
                &createdContext
            );
            using ComPtr<ID3D11Device> device = new(createdDevice);
            using ComPtr<ID3D11DeviceContext> context = new(createdContext);

            // An adapter without video support (a software renderer) cannot serve FFmpeg's device.
            if (created.Failed)
            {
                throw new NotSupportedException(
                    $"{identity} has no Direct3D 11.1 device with video support (0x{created.Value:X8})."
                );
            }

            using ComPtr<ID3D11Multithread> multithread = context.Query<ID3D11Multithread>();
            _ = multithread.Object.SetMultithreadProtected(1);
            Device = device.Query<ID3D11Device5>();
            _context = context.Query<ID3D11DeviceContext4>();
        }
    }

    /// <summary>Gets the device, borrowed: a Media Foundation device manager shares it too.</summary>
    public ComPtr<ID3D11Device5> Device { get; }

    /// <summary>The bridge to a Direct3D 12 device's adapter, opened on first use.</summary>
    /// <param name="adapter">The adapter, by its DXGI LUID.</param>
    /// <returns>The bridge, which lives as long as the process.</returns>
    public static D3D11Bridge For(GpuIdentity adapter) =>
        _bridges
            .GetOrAdd(
                adapter.Value,
                static (_, identity) => new Lazy<D3D11Bridge>(() => new D3D11Bridge(identity)),
                adapter
            )
            .Value;

    /// <summary>Whether an adapter has the device a bridge needs; asked once per adapter.</summary>
    /// <param name="adapter">The adapter, by its DXGI LUID.</param>
    /// <returns>Whether <see cref="For"/> succeeds for it.</returns>
    public static bool IsAvailable(GpuIdentity adapter)
    {
        try
        {
            _ = For(adapter);
            return true;
        }
        catch (NotSupportedException)
        {
            // Deliberately not logged: the answer is the outcome, and callers fall back to another path.
            return false;
        }
    }

    /// <summary>Opens a Direct3D 12 texture made to be shared on this device.</summary>
    /// <param name="device">The device it was made on.</param>
    /// <param name="resource">The texture.</param>
    /// <returns>The texture, owned by the caller.</returns>
    public ComPtr<ID3D11Texture2D> OpenTexture(
        ComPtr<ID3D12Device> device,
        ComPtr<ID3D12Resource> resource
    )
    {
        // SAFETY: a resource is a child of its device, and the call returns the texture with a reference.
        unsafe
        {
            using SafeFileHandle handle = Share(device, (ID3D12DeviceChild*)resource.Pointer);
            ID3D11Texture2D* texture;
            Device.Object.OpenSharedResource1(
                handle.DangerousGetHandle(),
                ComPtr<ID3D11Texture2D>.Id,
                (void**)&texture
            );
            return new ComPtr<ID3D11Texture2D>(texture);
        }
    }

    /// <summary>Opens a Direct3D 12 fence made to be shared on this device.</summary>
    /// <param name="device">The device it was made on.</param>
    /// <param name="fence">The fence.</param>
    /// <returns>The fence, owned by the caller.</returns>
    public ComPtr<ID3D11Fence> OpenFence(ComPtr<ID3D12Device> device, ComPtr<ID3D12Fence> fence)
    {
        // SAFETY: a fence is a child of its device, and the call returns the opened one with a reference.
        unsafe
        {
            using SafeFileHandle handle = Share(device, (ID3D12DeviceChild*)fence.Pointer);
            ID3D11Fence* opened;
            Device.Object.OpenSharedFence(
                handle.DangerousGetHandle(),
                ComPtr<ID3D11Fence>.Id,
                (void**)&opened
            );
            return new ComPtr<ID3D11Fence>(opened);
        }
    }

    /// <summary>
    /// A fence of this device, shared, and the same fence opened on a Direct3D 12 device: this device's
    /// context signals it and the Direct3D 12 queue waits for it.
    /// </summary>
    /// <param name="device">The device to open it on.</param>
    /// <returns>The fence here and there, both owned by the caller.</returns>
    public (ComPtr<ID3D11Fence> Fence, ComPtr<ID3D12Fence> Opened) CreateFence(
        ComPtr<ID3D12Device> device
    )
    {
        ComPtr<ID3D11Fence> fence = default;
        try
        {
            // SAFETY: the calls return their object with a reference, and the handle is ours to close.
            unsafe
            {
                ID3D11Fence* created;
                Device.Object.CreateFence(
                    0,
                    D3D11_FENCE_FLAG.D3D11_FENCE_FLAG_SHARED,
                    ComPtr<ID3D11Fence>.Id,
                    (void**)&created
                );
                fence = new ComPtr<ID3D11Fence>(created);
                nint shared;
                fence.Object.CreateSharedHandle(
                    pAttributes: null,
                    GenericAll,
                    lpName: null,
                    &shared
                );
                using SafeFileHandle handle = new(shared, ownsHandle: true);
                ID3D12Fence* opened;
                device.Object.OpenSharedHandle(shared, ComPtr<ID3D12Fence>.Id, (void**)&opened);
                return (fence, new ComPtr<ID3D12Fence>(opened));
            }
        }
        catch
        {
            fence.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Signals a fence of this device on its context, after every read already recorded there, and
    /// submits the context so a Direct3D 12 queue waiting on the fence is not left waiting for the next
    /// submission.
    /// </summary>
    /// <param name="fence">The fence.</param>
    /// <param name="value">The value.</param>
    public void Signal(ComPtr<ID3D11Fence> fence, ulong value)
    {
        // SAFETY: the fence is of this device, and the context holds it until it has signalled.
        unsafe
        {
            _context.Object.Signal(fence.Pointer, value);
            _context.Object.Flush();
        }
    }

    /// <safety>The child is an object of the device.</safety>
    private static unsafe SafeFileHandle Share(
        ComPtr<ID3D12Device> device,
        ID3D12DeviceChild* child
    )
    {
        nint handle;
        unsafe
        {
            device.Object.CreateSharedHandle(
                child,
                pAttributes: null,
                GenericAll,
                Name: null,
                &handle
            );
        }

        return new SafeFileHandle(handle, ownsHandle: true);
    }
}
