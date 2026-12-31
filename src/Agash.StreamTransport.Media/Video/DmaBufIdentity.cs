#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Agash.StreamTransport.Media;

/// <summary>
/// Which DMA-BUF a file descriptor refers to. Descriptors are handles: a producer that hands each plane
/// its own descriptor (PipeWire does) may give two numbers for one buffer, so buffers are told apart by
/// what the descriptors point at, the device and inode of the DMA-BUF.
/// </summary>
[SupportedOSPlatform("linux")]
public static partial class DmaBufIdentity
{
    /// <summary>The DMA-BUF's device and inode.</summary>
    /// <param name="fd">A descriptor of the DMA-BUF.</param>
    /// <returns>Its identity, the same for every descriptor of one buffer.</returns>
    /// <exception cref="IOException">The descriptor could not be examined.</exception>
    public static (ulong Device, ulong Inode) Of(int fd)
    {
        // st_dev and st_ino open struct stat on every Linux architecture.
        Span<ulong> stat = stackalloc ulong[32];

        // SAFETY: struct stat is at most 144 bytes on every Linux architecture, and this is 256.
        if (unsafe(GetStatus(fd, stat)) != 0)
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The DMA-BUF could not be identified (errno {Marshal.GetLastPInvokeError()})."
                )
            );
        }

        return (stat[0], stat[1]);
    }

    /// <safety><paramref name="status"/> holds a struct stat.</safety>
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static unsafe partial int GetStatus(int fd, Span<ulong> status);
}
