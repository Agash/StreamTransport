using System.Buffers;
using Agash.StreamTransport.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Adaptation;

/// <summary>
/// Spreads outgoing packets over time at the congestion controller's pacing rate, so a keyframe does not
/// leave as one burst that overflows a bottleneck queue, and so retransmissions and FEC repair spend the
/// same budget as the media. One send loop sends what may go and otherwise sleeps on the clock until the
/// next packet may go or another arrives.
/// </summary>
/// <remarks>
/// Sends run one at a time in queue order, so the callback may keep per-packet state (an SRTP context)
/// without locking.
/// </remarks>
public sealed partial class Pacer : IAsyncDisposable
{
    private readonly Func<PacedPacket, CancellationToken, ValueTask<bool>> _send;
    private readonly TimeProvider _time;
    private readonly long _origin;
    private readonly ILogger _logger;
    private readonly PacingQueue _queue;
    private readonly Lock _gate = new();
    private readonly WakeSignal _wake;
    private readonly CancellationTokenSource _stop = new();
    private readonly long[] _sentBytes = new long[Enum.GetValues<TrafficClass>().Length];
    private readonly Task _loop;

    /// <summary>Initializes a new instance of the <see cref="Pacer"/> class: a pacer sending through a callback.</summary>
    /// <param name="send">
    /// Sends one packet and returns whether it went out; one that did not costs no budget and is not counted.
    /// The pacer returns its buffer afterwards.
    /// </param>
    /// <param name="packetOverhead">
    /// Bytes each packet costs beyond its own length on the wire (for example UDP, IP and the SRTP tag),
    /// which the budget counts.
    /// </param>
    /// <param name="timeProvider">The clock pacing runs on; the system's when null.</param>
    /// <param name="logger">Where failed sends are logged.</param>
    public Pacer(
        Func<PacedPacket, CancellationToken, ValueTask<bool>> send,
        int packetOverhead = 0,
        TimeProvider? timeProvider = null,
        ILogger<Pacer>? logger = null
    )
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentOutOfRangeException.ThrowIfNegative(packetOverhead);
        _send = send;
        _time = timeProvider ?? TimeProvider.System;
        _origin = _time.GetTimestamp();
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _queue = new PacingQueue { PacketOverhead = packetOverhead };
        _wake = new WakeSignal(_time, () => Now);
        _loop = Task.Run(() => SendLoopAsync(_stop.Token));
    }

    /// <summary>Gets or sets the pacing rate in bits per second; zero sends without pacing.</summary>
    public long BitsPerSecond
    {
        get
        {
            lock (_gate)
            {
                return _queue.BitsPerSecond;
            }
        }
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            lock (_gate)
            {
                _queue.BitsPerSecond = value;
            }

            _wake.Signal();
        }
    }

    /// <summary>
    /// Gets or initializes whether a packet other than audio may go now, given its cost in bytes: the congestion controller's
    /// send window. Packets wait while it says no; <see cref="Wake"/> when it may have opened.
    /// </summary>
    public Func<int, bool>? Gate
    {
        get => _queue.Gate;
        init => _queue.Gate = value;
    }

    /// <summary>Gets how long the oldest packet waiting behind the rate or the window has waited.</summary>
    public TimeSpan QueueDelay
    {
        get
        {
            lock (_gate)
            {
                return _queue.QueueDelay(Now);
            }
        }
    }

    /// <summary>Gets how long the oldest video packet has waited.</summary>
    public TimeSpan VideoQueueDelay
    {
        get
        {
            lock (_gate)
            {
                return _queue.QueueDelay(TrafficClass.Video, Now);
            }
        }
    }

    private TimeSpan Now => _time.GetElapsedTime(_origin);

    /// <summary>Looks at the queue again now, after something that may let a waiting packet go.</summary>
    public void Wake() => _wake.Signal();

    /// <summary>Queues a packet; the pacer owns its buffer from here.</summary>
    /// <param name="packet">The packet.</param>
    public void Enqueue(PacedPacket packet)
    {
        lock (_gate)
        {
            _queue.Enqueue(packet, Now);
        }

        _wake.Signal();
    }

    /// <summary>
    /// Drops the video that waits, with its retransmissions and repairs, so a keyframe queued next goes out
    /// without them.
    /// </summary>
    /// <returns>How many packets were dropped.</returns>
    public int DiscardVideo() =>
        Discard(
            _queue
                .Take(TrafficClass.Retransmission)
                .Concat(_queue.Take(TrafficClass.Video))
                .Concat(_queue.Take(TrafficClass.Repair))
        );

    /// <summary>Drops everything that waits: the path it was for is gone.</summary>
    /// <returns>How many packets were dropped.</returns>
    public int Discard() => Discard(_queue.Clear());

    /// <summary>
    /// The bytes sent so far in a class, counting the per-packet overhead. Sampling two points gives the
    /// class's rate, from which the media side subtracts repair traffic from the encoder's target.
    /// </summary>
    /// <param name="trafficClass">The class.</param>
    /// <returns>The bytes.</returns>
    public long SentBytes(TrafficClass trafficClass) =>
        Interlocked.Read(ref _sentBytes[(int)trafficClass]);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        lock (_gate)
        {
            foreach (PacedPacket packet in _queue.Clear())
            {
                ArrayPool<byte>.Shared.Return(packet.Buffer);
            }
        }

        _stop.Dispose();
    }

    // The queue yields as it is enumerated, so the packets are taken under the lock.
    private int Discard(IEnumerable<PacedPacket> packets)
    {
        int dropped = 0;
        lock (_gate)
        {
            foreach (PacedPacket packet in packets)
            {
                ArrayPool<byte>.Shared.Return(packet.Buffer);
                dropped++;
            }
        }

        return dropped;
    }

    private async Task SendLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                PacingStep step;
                TimeSpan now;
                lock (_gate)
                {
                    now = Now;
                    step = _queue.Next(now);
                }

                if (step.Packet is { } packet)
                {
                    await SendAsync(packet, cancellationToken).ConfigureAwait(false);
                }
                else if (step.Wait is { } wait)
                {
                    _ = await _wake
                        .WaitUntilAsync(now + wait, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await _wake.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: cancellation is how the pacer stops.
        }
    }

    private async ValueTask SendAsync(PacedPacket packet, CancellationToken cancellationToken)
    {
        // Counted as it is handed over, so whatever sees the packet sent sees it counted; one that does not
        // go out is taken back, or repairs that were never sent would shrink the video's share.
        int bytes = packet.Length + _queue.PacketOverhead;
        _ = Interlocked.Add(ref _sentBytes[(int)packet.Class], bytes);
        try
        {
            if (!await _send(packet, cancellationToken).ConfigureAwait(false))
            {
                _ = Interlocked.Add(ref _sentBytes[(int)packet.Class], -bytes);
                lock (_gate)
                {
                    _queue.Refund(packet);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // One failed send (a transient socket error, a connection closing) drops that packet; the
            // transport's recovery repairs it, and the loop carries on.
            _ = Interlocked.Add(ref _sentBytes[(int)packet.Class], -bytes);
            LogSendFailed(exception, packet.Class);
        }
        catch (OperationCanceledException)
        {
            _ = Interlocked.Add(ref _sentBytes[(int)packet.Class], -bytes);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet.Buffer);
        }
    }

    [LoggerMessage(2600, LogLevel.Debug, "Sending a {TrafficClass} packet failed; it is dropped.")]
    private partial void LogSendFailed(Exception exception, TrafficClass trafficClass);
}
