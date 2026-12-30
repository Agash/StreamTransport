using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>The audio devices of the system.</summary>
internal static class WasapiDevices
{
    private const uint ReadAccess = 0;

    /// <summary>Opens a service of a device, such as its stream.</summary>
    /// <typeparam name="T">The service's interface.</typeparam>
    /// <param name="endpoint">Which device.</param>
    /// <param name="deviceId">A device of its own instead of the default; null for the default.</param>
    /// <returns>The service, owned by the caller.</returns>
    public static ComPtr<T> Activate<T>(WasapiEndpoint endpoint, string? deviceId = null)
        where T : unmanaged
    {
        using ComPtr<IMMDeviceEnumerator> devices = Enumerator();
        using ComPtr<IMMDevice> device = deviceId is null
            ? Default(
                devices,
                endpoint == WasapiEndpoint.DefaultCapture ? EDataFlow.eCapture : EDataFlow.eRender,
                out HResult result
            )
            : Find(devices, deviceId, out result);
        result.ThrowIfFailed();
        T* service;

        // SAFETY: the call returns the service with a reference.
        unsafe
        {
            device.Object.Activate(
                ComPtr<T>.Id,
                (uint)CLSCTX.CLSCTX_INPROC_SERVER,
                pActivationParams: null,
                (void**)&service
            );
            return new ComPtr<T>(service);
        }
    }

    /// <summary>The active output devices.</summary>
    /// <returns>The devices.</returns>
    public static List<WasapiOutput> Outputs()
    {
        using ComPtr<IMMDeviceEnumerator> devices = Enumerator();

        // With no output device there is no default to flag, and the list is empty.
        using ComPtr<IMMDevice> fallback = Default(devices, EDataFlow.eRender, out _);
        string? defaultId = fallback.IsNull ? null : Id(fallback);
        IMMDeviceCollection* active;
        uint count;

        // SAFETY: the calls fill in what they are given, and return their object with a reference.
        unsafe
        {
            devices.Object.EnumAudioEndpoints(
                EDataFlow.eRender,
                NativeMethods.DEVICE_STATE_ACTIVE,
                &active
            );
            using ComPtr<IMMDeviceCollection> collection = new(active);
            collection.Object.GetCount(&count);
            List<WasapiOutput> outputs = [with((int)count)];
            for (uint index = 0; index < count; index++)
            {
                IMMDevice* item;
                collection.Object.Item(index, &item);
                using ComPtr<IMMDevice> device = new(item);
                string id = Id(device);
                outputs.Add(new WasapiOutput(id, Name(device) ?? id, id == defaultId));
            }

            return outputs;
        }
    }

    // COM is ready on every thread: .NET puts its threads in the multithreaded apartment, and the enumerator
    // works from a user interface's as well.
    private static ComPtr<IMMDeviceEnumerator> Enumerator()
    {
        Guid type = typeof(MMDeviceEnumerator).GUID;
        Guid id = ComPtr<IMMDeviceEnumerator>.Id;
        IMMDeviceEnumerator* devices;

        // SAFETY: the call returns the enumerator with a reference.
        unsafe
        {
            NativeMethods
                .CoCreateInstance(
                    &type,
                    pUnkOuter: null,
                    (uint)CLSCTX.CLSCTX_INPROC_SERVER,
                    &id,
                    (void**)&devices
                )
                .ThrowIfFailed();
            return new ComPtr<IMMDeviceEnumerator>(devices);
        }
    }

    private static ComPtr<IMMDevice> Default(
        ComPtr<IMMDeviceEnumerator> devices,
        EDataFlow flow,
        out HResult result
    )
    {
        IMMDevice* device = null;

        // SAFETY: the call returns the device with a reference, or none.
        unsafe
        {
            result = devices.Object.GetDefaultAudioEndpoint(flow, ERole.eMultimedia, &device);
            return new ComPtr<IMMDevice>(device);
        }
    }

    private static ComPtr<IMMDevice> Find(
        ComPtr<IMMDeviceEnumerator> devices,
        string id,
        out HResult result
    )
    {
        IMMDevice* device = null;
        fixed (char* text = id)
        {
            // SAFETY: the text is pinned for the call, which returns the device with a reference, or none.
            unsafe
            {
                result = devices.Object.GetDevice(text, &device);
                return new ComPtr<IMMDevice>(device);
            }
        }
    }

    private static string Id(ComPtr<IMMDevice> device)
    {
        char* id;

        // SAFETY: the call returns a text the caller frees.
        unsafe
        {
            device.Object.GetId(&id);
            return NativeText.Take(id);
        }
    }

    private static string? Name(ComPtr<IMMDevice> device)
    {
        // SAFETY: the store and the value are filled in by the calls, and both are let go of here.
        unsafe
        {
            IPropertyStore* opened;
            device.Object.OpenPropertyStore(ReadAccess, &opened);
            using ComPtr<IPropertyStore> store = new(opened);
            PropertyVariant value = default;
            store.Object.GetValue(NativeMethods.PKEY_Device_FriendlyName, &value);
            try
            {
                return value.Text;
            }
            finally
            {
                _ = NativeMethods.PropVariantClear(&value);
            }
        }
    }
}
