using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// The implicit fences of a DMA-BUF: what its other users' GPU work still has to finish, kept by the kernel for
/// producers that hand over no sync point (linux/dma-buf.h).
/// </summary>
internal static class DmaBufFences
{
    // DMA_BUF_IOCTL_EXPORT_SYNC_FILE and its flags.
    private const nuint ExportSyncFile = 0xC0086202;
    private const uint SyncRead = 1;
    private const uint SyncReadWrite = 3;

    /// <summary>The fences as a sync file, which a GPU waits on.</summary>
    /// <param name="dmabuf">The DMA-BUF.</param>
    /// <param name="write">Whether it is to be written, which waits for every user and not only its writers.</param>
    /// <returns>The sync file, the caller's; null when the kernel cannot export them (before Linux 6.0).</returns>
    public static int? Export(int dmabuf, bool write)
    {
        DmaBufSyncFile export = new() { Flags = write ? SyncReadWrite : SyncRead, Fd = -1 };

        // SAFETY: the request takes this structure, a local that outlives the call.
        unsafe
        {
            return Libc.Ioctl(dmabuf, ExportSyncFile, &export) == 0 ? export.Fd : null;
        }
    }

    /// <summary>
    /// Waits on the CPU for the fences, where the kernel cannot hand them over: a DMA-BUF polls readable once its
    /// writers are done, and writable once every user is.
    /// </summary>
    /// <param name="dmabuf">The DMA-BUF.</param>
    /// <param name="write">Whether it is to be written.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>False when they did not finish in time.</returns>
    public static bool Wait(int dmabuf, bool write, TimeSpan timeout)
    {
        Libc.PollFd poll = new() { Fd = dmabuf, Events = write ? Libc.PollOut : Libc.PollIn };
        int result;
        do
        {
            // SAFETY: one descriptor is stated and given, a local that outlives the call.
            result = unsafe(Libc.Poll(&poll, 1, (int)timeout.TotalMilliseconds));
        } while (result < 0 && Marshal.GetLastPInvokeError() == Libc.EIntr);

        return result > 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DmaBufSyncFile
    {
        public uint Flags;
        public int Fd;
    }
}
