using System.Globalization;

namespace StreamTransport.Cli;

/// <summary>What the process has used by a moment: the difference between two is what a stream costs.</summary>
/// <param name="At">The moment.</param>
/// <param name="Cpu">Processor time over all threads.</param>
/// <param name="Allocated">Managed bytes allocated.</param>
/// <param name="Collections">Garbage collections of any generation.</param>
/// <param name="Paused">How long collections stopped the process.</param>
internal sealed record ProcessCost(
    DateTimeOffset At,
    TimeSpan Cpu,
    long Allocated,
    int Collections,
    TimeSpan Paused
)
{
    public static ProcessCost Now(TimeProvider time) =>
        new(
            time.GetUtcNow(),
            Environment.CpuUsage.TotalTime,
            GC.GetTotalAllocatedBytes(),
            GC.CollectionCount(0),
            GC.GetTotalPauseDuration()
        );

    /// <summary>The cost since an earlier moment.</summary>
    /// <param name="earlier">The earlier moment.</param>
    /// <returns>It, as one line.</returns>
    public string Since(ProcessCost earlier)
    {
        double seconds = (At - earlier.At).TotalSeconds;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(Cpu - earlier.Cpu).TotalSeconds / seconds * 100:0.0} % of a core, {(Allocated - earlier.Allocated) / seconds / 1024:0.0} KiB/s allocated, {Collections - earlier.Collections} collections pausing {(Paused - earlier.Paused).TotalMilliseconds:0.0} ms, over {seconds:0.0} s"
        );
    }
}
