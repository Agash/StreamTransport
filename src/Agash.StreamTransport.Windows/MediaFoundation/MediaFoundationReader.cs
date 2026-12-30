using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Direct3D12;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>
/// A camera's source and a reader of its first video stream. Each reader has a source of its own: a source a
/// reader has streamed from does not always start again for the next one.
/// </summary>
/// <remarks>
/// On its own it hands out the camera's own formats in memory. On a GPU it may insert Direct3D 11 transforms (the
/// DXVA video processor, a hardware decoder), which hand out samples in textures there.
/// </remarks>
internal sealed class MediaFoundationReader : IDisposable
{
    // MF_SOURCE_READER_FIRST_VIDEO_STREAM.
    private const uint VideoStream = 0xFFFF_FFFC;

    private readonly ComPtr<IMFMediaSource> _source;
    private readonly ComPtr<IMFSourceReader> _reader;

    /// <summary>Initializes a new instance of the <see cref="MediaFoundationReader"/> class: opens a camera.</summary>
    /// <param name="link">The camera's symbolic link.</param>
    /// <param name="callback">
    /// What answers each request for a sample; without one the reader is only asked about the camera. With one a
    /// flush cancels the request outstanding, which a blocking read of a camera that sends nothing cannot be.
    /// </param>
    /// <param name="gpu">The adapter to read on; null reads in memory.</param>
    public MediaFoundationReader(
        string link,
        MediaFoundationCallback? callback = null,
        GpuIdentity? gpu = null
    )
    {
        Gpu = gpu;
        try
        {
            _source = MediaFoundationPlatform.Source(link);
            _reader = Create(callback);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the adapter the camera is read on; null when it is read in memory.</summary>
    public GpuIdentity? Gpu { get; }

    /// <summary>Gets what the reader delivers.</summary>
    public MediaFoundationPicture Picture { get; private set; }

    /// <summary>The camera's modes the media model has.</summary>
    /// <returns>Each mode, and the native type it is.</returns>
    public List<(VideoInputMode Mode, uint Type)> NativeModes()
    {
        List<(VideoInputMode, uint)> modes = [];
        for (uint index = 0; ; index++)
        {
            using ComPtr<IMFMediaType> type = NativeType(index, out HResult result);
            if (result.Value == NativeMethods.MF_E_NO_MORE_TYPES)
            {
                return modes;
            }

            result.ThrowIfFailed();
            if (new MediaFoundationType(type).Mode is { } mode)
            {
                modes.Add((mode, index));
            }
        }
    }

    /// <summary>
    /// Chooses the camera's native type. On a GPU the reader delivers it as NV12, converted by its video
    /// processor there when the camera sends another format.
    /// </summary>
    /// <param name="index">The native type.</param>
    public void Choose(uint index)
    {
        using ComPtr<IMFMediaType> native = NativeType(index, out HResult result);
        result.ThrowIfFailed();
        Set(native);
        if (Gpu is not null)
        {
            using ComPtr<IMFMediaType> nv12 = Nv12();
            Set(nv12);
        }

        ReadPicture();
    }

    /// <summary>Learns what the reader delivers, after it changed that itself.</summary>
    public void ReadPicture()
    {
        IMFMediaType* current;

        // SAFETY: the call returns the type with a reference.
        unsafe
        {
            _reader.Object.GetCurrentMediaType(VideoStream, &current);
            using ComPtr<IMFMediaType> held = new(current);
            MediaFoundationType type = new(held);
            VideoInputMode mode = type.Mode
                ?? throw new NotSupportedException(
                    "The camera changed to a format this provider does not deliver."
                );
            Picture = new MediaFoundationPicture(
                new VideoFormat(mode.PixelFormat, mode.Size.Width, mode.Size.Height),
                type.Color(mode.PixelFormat),
                type.Stride
            );
        }
    }

    /// <summary>Asks for the next sample, which the callback is handed.</summary>
    /// <returns>Whether it was asked for.</returns>
    public HResult Request() =>
        // SAFETY: an asynchronous reader takes no pointers.
        unsafe(_reader.Object.ReadSample(VideoStream, 0, pdwActualStreamIndex: null, pdwStreamFlags: null, pllTimestamp: null, ppSample: null));

    /// <summary>Cancels the sample asked for; the callback is told once it is.</summary>
    /// <returns>Whether that began.</returns>
    public HResult Flush() =>
        // SAFETY: the method takes no pointer.
        unsafe(_reader.Object.Flush(VideoStream));

    public void Dispose()
    {
        _reader.Dispose();
        if (!_source.IsNull)
        {
            // SAFETY: the method takes no pointer. A camera that was unplugged is shut down already.
            _ = unsafe(_source.Object.Shutdown());
            _source.Dispose();
        }
    }

    private static ComPtr<IMFMediaType> Nv12()
    {
        IMFMediaType* created;

        // SAFETY: the type comes with a reference, and copies the identifiers.
        unsafe
        {
            NativeMethods.MFCreateMediaType(&created).ThrowIfFailed();
            ComPtr<IMFMediaType> type = new(created);
            type.Object.SetGUID(NativeMethods.MF_MT_MAJOR_TYPE, NativeMethods.MFMediaType_Video);
            type.Object.SetGUID(NativeMethods.MF_MT_SUBTYPE, NativeMethods.MFVideoFormat_NV12);
            return type;
        }
    }

    // The bridge's Direct3D 11 device, as Media Foundation shares one among its transforms.
    private static ComPtr<IMFDXGIDeviceManager> DeviceManager(GpuIdentity gpu)
    {
        ComPtr<ID3D11Device5> device = D3D11Bridge.For(gpu).Device;
        IMFDXGIDeviceManager* created;
        uint token;

        // SAFETY: the manager comes with a reference, and adds its own to the device.
        unsafe
        {
            NativeMethods.MFCreateDXGIDeviceManager(&token, &created).ThrowIfFailed();
            ComPtr<IMFDXGIDeviceManager> manager = new(created);
            manager.Object.ResetDevice(device.Pointer, token);
            return manager;
        }
    }

    private ComPtr<IMFSourceReader> Create(MediaFoundationCallback? callback)
    {
        using ComPtr<IMFAttributes> attributes = MediaFoundationPlatform.Attributes(5);
        using ComPtr<IMFDXGIDeviceManager> manager = Gpu is { } gpu ? DeviceManager(gpu) : default;
        IMFSourceReader* reader;

        // SAFETY: the attributes add references of their own, and the reader comes with one.
        unsafe
        {
            // The source is shut down with this, its owner.
            attributes.Object.SetUINT32(
                NativeMethods.MF_SOURCE_READER_DISCONNECT_MEDIASOURCE_ON_SHUTDOWN,
                1
            );
            if (callback is not null)
            {
                attributes.Object.SetUnknown(
                    NativeMethods.MF_SOURCE_READER_ASYNC_CALLBACK,
                    callback.Pointer
                );
            }

            if (manager.IsNull)
            {
                attributes.Object.SetUINT32(NativeMethods.MF_READWRITE_DISABLE_CONVERTERS, 1);
            }
            else
            {
                attributes.Object.SetUnknown(
                    NativeMethods.MF_SOURCE_READER_D3D_MANAGER,
                    manager.Pointer
                );
                attributes.Object.SetUINT32(
                    NativeMethods.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS,
                    1
                );
                attributes.Object.SetUINT32(
                    NativeMethods.MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING,
                    1
                );
            }

            NativeMethods
                .MFCreateSourceReaderFromMediaSource(_source.Pointer, attributes.Pointer, &reader)
                .ThrowIfFailed();
            return new ComPtr<IMFSourceReader>(reader);
        }
    }

    private ComPtr<IMFMediaType> NativeType(uint index, out HResult result)
    {
        IMFMediaType* type = null;

        // SAFETY: the call returns the type with a reference, or none.
        unsafe
        {
            result = _reader.Object.GetNativeMediaType(VideoStream, index, &type);
            return new ComPtr<IMFMediaType>(type);
        }
    }

    private void Set(ComPtr<IMFMediaType> type)
    {
        // SAFETY: the reader copies the type.
        unsafe
        {
            _reader.Object.SetCurrentMediaType(VideoStream, pdwReserved: null, type.Pointer);
        }
    }
}
