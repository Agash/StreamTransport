using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// Explicit synchronisation for a DMA-BUF (a DRM syncobj timeline, as PipeWire's SyncTimeline meta
/// carries): wait for the acquire point before reading, signal the release point when done.
/// </summary>
/// <param name="AcquireSyncobj">The syncobj's file descriptor for the acquire point.</param>
/// <param name="AcquirePoint">The timeline point the producer signals when the buffer is ready.</param>
/// <param name="ReleaseSyncobj">The syncobj's file descriptor for the release point.</param>
/// <param name="ReleasePoint">The timeline point the consumer signals when it is done.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct DrmSyncTimeline(
    int AcquireSyncobj,
    ulong AcquirePoint,
    int ReleaseSyncobj,
    ulong ReleasePoint
);
