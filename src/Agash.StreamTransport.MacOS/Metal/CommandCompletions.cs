using Foundation;
using Metal;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>
/// Hands on the results of GPU work as its command buffers complete, in the order they were committed
/// and one at a time, so a stage delivers finished frames without a thread waiting for the GPU.
/// </summary>
/// <remarks>
/// Results are handed on from the thread pool: Metal completes all the work of a queue on one thread, where
/// a slow consumer of one stream would hold up every other. Only so much work is underway at a time, and a
/// result being handed on counts, so a consumer that is slower than its source holds the source back and
/// frames never pile up on their way to it.
/// </remarks>
internal sealed class CommandCompletions : IThreadPoolWorkItem
{
    // One result with the consumer while the next is made.
    private const int Underway = 2;

    private readonly SemaphoreSlim _places = new(Underway, Underway);
    private readonly Lock _gate = new();
    private readonly Queue<Entry> _entries = new();
    private bool _delivering;

    /// <summary>Waits for a place for work, which <see cref="Commit"/> then fills or <see cref="Release"/> gives back.</summary>
    /// <remarks>Call it with no lock held that handing on a result takes.</remarks>
    public void Reserve() => _places.Wait();

    /// <summary>Takes a place for work if one is free.</summary>
    /// <returns>Whether there was one.</returns>
    public bool TryReserve() => _places.Wait(0);

    /// <summary>Gives back a reserved place that no work was committed for.</summary>
    public void Release() => _places.Release();

    /// <summary>
    /// Commits work in a reserved place; <paramref name="then"/> runs once it and all work committed before it
    /// have completed, and the place is free after that.
    /// </summary>
    /// <param name="commands">The command buffer, not yet committed.</param>
    /// <param name="then">Called with the failure, or null when the work ran.</param>
    public void Commit(IMTLCommandBuffer commands, Action<string?> then)
    {
        Entry entry = new(then);
        lock (_gate)
        {
            _entries.Enqueue(entry);
        }

        commands.AddCompletedHandler(completed =>
            Complete(
                entry,
                completed.Status == MTLCommandBufferStatus.Error
                    ? completed.Error?.LocalizedDescription ?? "the command buffer failed"
                    : null
            )
        );
        commands.Commit();
    }

    /// <summary>Hands on every completed result at the head, in order.</summary>
    void IThreadPoolWorkItem.Execute()
    {
        while (true)
        {
            Entry entry;
            lock (_gate)
            {
                if (!_entries.TryPeek(out entry!) || !entry.Done)
                {
                    _delivering = false;
                    return;
                }

                _ = _entries.Dequeue();
            }

            try
            {
                // Metal hands back autoreleased objects, and nothing drains them on a pool thread.
                using NSAutoreleasePool autoreleased = new();
                entry.Then(entry.Failure);
            }
            finally
            {
                _ = _places.Release();
            }
        }
    }

    private void Complete(Entry entry, string? failure)
    {
        lock (_gate)
        {
            entry.Failure = failure;
            entry.Done = true;
            if (_delivering)
            {
                return;
            }

            _delivering = true;
        }

        _ = ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
    }

    private sealed class Entry(Action<string?> then)
    {
        public readonly Action<string?> Then = then;
        public string? Failure;
        public bool Done;
    }
}
