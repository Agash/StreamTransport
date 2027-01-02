using System.Runtime.InteropServices;
using static Agash.StreamTransport.Linux.Libc;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>Asks the kernel's node with <c>VIDIOC_QUERYCAP</c>.</summary>
internal sealed class V4l2NodeReader : IV4l2NodeReader
{
    /// <inheritdoc/>
    public V4l2Node Read(string path)
    {
        int fd = Open(path, ORdWr | ONonBlock | OCloExec);
        if (fd < 0)
        {
            return new V4l2Node(Marshal.GetLastPInvokeError(), string.Empty, string.Empty, 0);
        }

        try
        {
            Capability capability = default;
            return Control(fd, QueryCap, ref capability) < 0
                ? new V4l2Node(Marshal.GetLastPInvokeError(), string.Empty, string.Empty, 0)
                : new V4l2Node(
                    0,
                    Text(capability.Driver),
                    capability.Card.ToString(),
                    capability.Effective
                );
        }
        finally
        {
            _ = Close(fd);
        }
    }
}
