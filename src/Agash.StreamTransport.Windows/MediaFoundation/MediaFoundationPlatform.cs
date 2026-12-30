using System.Runtime.InteropServices;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>Media Foundation, started on first use for the life of the process.</summary>
internal static class MediaFoundationPlatform
{
    private static readonly Lazy<bool> _started = new(static () =>
    {
        NativeMethods
            .MFStartup(NativeMethods.MF_VERSION, NativeMethods.MFSTARTUP_NOSOCKET)
            .ThrowIfFailed();
        return true;
    });

    /// <summary>The cameras Windows lists.</summary>
    /// <returns>Each one's name, and the symbolic link that opens it.</returns>
    public static List<(string Name, string Link)> Cameras()
    {
        using ComPtr<IMFAttributes> wanted = VideoCapture();
        IMFActivate** devices;
        uint count;

        // SAFETY: the call returns an array to free, of as many devices to release as it states.
        unsafe
        {
            NativeMethods.MFEnumDeviceSources(wanted.Pointer, &devices, &count).ThrowIfFailed();
            try
            {
                List<(string, string)> cameras = [with((int)count)];
                foreach (nint device in new ReadOnlySpan<nint>(devices, (int)count))
                {
                    ComPtr<IMFActivate> camera = new(device);
                    cameras.Add(
                        (
                            Text(camera, NativeMethods.MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME),
                            Text(
                                camera,
                                NativeMethods.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK
                            )
                        )
                    );
                }

                return cameras;
            }
            finally
            {
                foreach (nint device in new ReadOnlySpan<nint>(devices, (int)count))
                {
                    new ComPtr<IMFActivate>(device).Dispose();
                }

                Marshal.FreeCoTaskMem((nint)devices);
            }
        }
    }

    /// <summary>A camera's source.</summary>
    /// <param name="link">The camera's symbolic link.</param>
    /// <returns>The source, owned by the caller, who shuts it down.</returns>
    public static ComPtr<IMFMediaSource> Source(string link)
    {
        using ComPtr<IMFAttributes> wanted = VideoCapture();
        IMFMediaSource* source;
        fixed (char* text = link)
        {
            // SAFETY: the text is copied during its call, and the source comes with a reference.
            unsafe
            {
                wanted.Object.SetString(
                    NativeMethods.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK,
                    text
                );
                NativeMethods.MFCreateDeviceSource(wanted.Pointer, &source).ThrowIfFailed();
                return new ComPtr<IMFMediaSource>(source);
            }
        }
    }

    /// <summary>An empty set of attributes.</summary>
    /// <param name="count">How many it is made for.</param>
    /// <returns>The attributes, owned by the caller.</returns>
    public static ComPtr<IMFAttributes> Attributes(uint count)
    {
        _ = _started.Value;
        IMFAttributes* attributes;

        // SAFETY: the call returns the attributes with a reference.
        unsafe
        {
            NativeMethods.MFCreateAttributes(&attributes, count).ThrowIfFailed();
            return new ComPtr<IMFAttributes>(attributes);
        }
    }

    private static ComPtr<IMFAttributes> VideoCapture()
    {
        ComPtr<IMFAttributes> attributes = Attributes(2);

        // SAFETY: both identifiers are copied during the call.
        unsafe
        {
            attributes.Object.SetGUID(
                NativeMethods.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE,
                NativeMethods.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID
            );
        }

        return attributes;
    }

    private static string Text(ComPtr<IMFActivate> device, in Guid key)
    {
        char* text;
        uint length;

        // SAFETY: the call returns a text the caller frees.
        unsafe
        {
            device.Object.GetAllocatedString(key, &text, &length);
            return NativeText.Take(text);
        }
    }
}
