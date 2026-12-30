using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Agash.StreamTransport.Tests;

/// <summary>
/// An in-memory <see cref="ISignalingChannel"/> that delivers everything sent on it to its
/// <see cref="Peer"/>, in order, on a background pump. Two instances cross-linked as peers stand in
/// for the network so a sender and receiver can negotiate in one process.
/// </summary>
internal sealed class LoopbackSignaling : ISignalingChannel
{
    private readonly Channel<object> _sent = Channel.CreateUnbounded<object>();
    private readonly SignalingInbox _inbox = new();
    private readonly Task _pump;

    public LoopbackSignaling() => _pump = Task.Run(PumpAsync);

    public LoopbackSignaling? Peer { get; set; }

    /// <summary>Gets what was sent on this channel, in order.</summary>
    public ConcurrentQueue<object> Sent { get; } = new();

    // Two channels linked to each other.
    public static (LoopbackSignaling A, LoopbackSignaling B) Pair()
    {
        LoopbackSignaling a = new();
        LoopbackSignaling b = new() { Peer = a };
        a.Peer = b;
        return (a, b);
    }

    public ValueTask<IDisposable> ConnectAsync(
        ISignalingReceiver receiver,
        CancellationToken cancellationToken = default
    ) => _inbox.ConnectAsync(receiver, cancellationToken);

    public Task SendDescriptionAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    )
    {
        Sent.Enqueue(description);
        // ! Pair links the two before either sends.
        Peer!._sent.Writer.TryWrite(description);
        return Task.CompletedTask;
    }

    public Task SendCandidateAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    )
    {
        Sent.Enqueue(candidate);
        // ! Pair links the two before either sends.
        Peer!._sent.Writer.TryWrite(candidate);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _sent.Writer.TryComplete();
        await _pump.ConfigureAwait(false);
    }

    private async Task PumpAsync()
    {
        await foreach (object item in _sent.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            switch (item)
            {
                case SessionDescription description:
                    await _inbox.DeliverAsync(description).ConfigureAwait(false);
                    break;
                case IceCandidateInit candidate:
                    await _inbox.DeliverAsync(candidate).ConfigureAwait(false);
                    break;
            }
        }
    }
}
