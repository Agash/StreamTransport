using System.Collections.Concurrent;

namespace Agash.StreamTransport.WebRtc.Tests;

// The RTP timestamps that arrived, each awaitable.
internal sealed class Arrivals
{
    private readonly ConcurrentDictionary<uint, TaskCompletionSource> _arrived = new();

    public void Record(uint timestamp) => Signal(timestamp).TrySetResult();

    public Task Of(uint timestamp) => Signal(timestamp).Task;

    private TaskCompletionSource Signal(uint timestamp) =>
        _arrived.GetOrAdd(timestamp, static _ => new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        ));
}
