using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// Blocks on a DMA-BUF picture's DRM sync point in the kernel, for a reader with no way to wait on the GPU:
// VA-API, which takes buffers as they are. A thread waits in the driver; nothing polls.
[SupportedOSPlatform("linux")]
internal static partial class DrmSync
{
    private const uint WaitForSubmit = 1 << 1;

    private const int ETIME = 62;
    private const int ReadWrite = 2;
    private const int CloseOnExec = 0x80000;

    private static readonly ConcurrentDictionary<ulong, int> _devices = new();

    /// <summary>Waits until the producer has signalled the picture's acquire point.</summary>
    /// <exception cref="TimeoutException">It was not signalled in time.</exception>
    public static void Wait(in DrmSyncTimeline sync, GpuIdentity device, TimeSpan timeout)
    {
        int drm = Device(device);
        Check(
            SyncobjFromDescriptor(drm, sync.AcquireSyncobj, out uint handle),
            "drmSyncobjFDToHandle"
        );
        try
        {
            ulong point = sync.AcquirePoint;
            long deadline = MonotonicNanoseconds() + (long)(timeout.TotalMilliseconds * 1_000_000);
            int result = WaitTimeline(
                drm,
                ref handle,
                ref point,
                1,
                deadline,
                WaitForSubmit,
                out _
            );
            if (result == -ETIME || Marshal.GetLastPInvokeError() == ETIME)
            {
                throw new TimeoutException("The producer's GPU did not finish writing the frame.");
            }

            Check(result, "drmSyncobjTimelineWait");
        }
        finally
        {
            _ = DestroySyncobj(drm, handle);
        }
    }

    // The GPU's render node, opened once for the life of the process.
    private static int Device(GpuIdentity device) => _devices.GetOrAdd(device.Value, static dev =>
        {
            uint major = (uint)(((dev >> 32) & 0xfffff000) | ((dev >> 8) & 0xfff));
            uint minor = (uint)(((dev >> 12) & 0xffffff00) | (dev & 0xff));
            string path = $"/dev/char/{major}:{minor}";
            int fd = Open(path, ReadWrite | CloseOnExec);
            return fd >= 0
                ? fd
                : throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{path} did not open (errno {Marshal.GetLastPInvokeError()})."
                    )
                );
        });

    // The kernel's deadline is on CLOCK_MONOTONIC, which .NET's system clock counts on Linux.
    private static long MonotonicNanoseconds() =>
        TimeProvider.System.GetElapsedTime(0).Ticks * TimeSpan.NanosecondsPerTick;

    private static void Check(int result, string call)
    {
        if (result != 0)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{call} failed: {result} (errno {Marshal.GetLastPInvokeError()})."
                )
            );
        }
    }

    /// <safety>The path is passed as a string that ends, and only read.</safety>
    [LibraryImport(
        "libc",
        EntryPoint = "open",
        StringMarshalling = StringMarshalling.Utf8,
        SetLastError = true
    )]
    private static safe partial int Open(string path, int flags);

    /// <safety>Takes descriptors by number and writes the handle to a variable of its size.</safety>
    [LibraryImport("libdrm.so.2", EntryPoint = "drmSyncobjFDToHandle", SetLastError = true)]
    private static safe partial int SyncobjFromDescriptor(int fd, int objectFd, out uint handle);

    /// <safety>One handle and one point are passed by reference; every caller passes a count of 1.</safety>
    [LibraryImport("libdrm.so.2", EntryPoint = "drmSyncobjTimelineWait", SetLastError = true)]
    private static safe partial int WaitTimeline(
        int fd,
        ref uint handles,
        ref ulong points,
        uint count,
        long timeoutNanoseconds,
        uint flags,
        out uint firstSignaled
    );

    /// <safety>Takes numbers: a handle that does not exist is an error the call returns.</safety>
    [LibraryImport("libdrm.so.2", EntryPoint = "drmSyncobjDestroy")]
    private static safe partial int DestroySyncobj(int fd, uint handle);
}
