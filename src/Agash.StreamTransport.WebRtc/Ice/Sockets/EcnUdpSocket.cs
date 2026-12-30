using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Threading;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// A UDP <see cref="IIceSocket"/> that reads and sets each datagram's traffic class, which congestion control
/// needs for ECN (<see cref="NativeDatagrams"/>). The system's receive call blocks, so a thread of the socket's
/// own makes it; sends are synchronous, which keeps the socket in blocking mode for that thread. Marks are best
/// effort: where the system refuses an option the socket works without them.
/// </summary>
internal sealed class EcnUdpSocket : IIceSocket, IValueTaskSource<IceReceiveResult>
{
    private const int MaxDatagram = 2048;
    private const int MaxConsecutiveErrors = 16;
    private const int Queued = 64;

    private readonly Socket _socket;
    private readonly NativeDatagrams _datagrams;
    private readonly Thread _recvThread;

    // The datagrams the receive thread has read and the reader has not, oldest first. When the reader
    // falls behind, the oldest is dropped: the receive thread never blocks, and a stale datagram is
    // expendable. Guarded by itself; the reader waits on _arrived, which allocates nothing per wait.
    private readonly Received[] _queue = new Received[Queued];
    private readonly WakeSignal _arrived = new();
    private readonly Action _woken;
    private int _head;
    private int _count;
    private bool _completed;
    private volatile bool _stopping;

    // The one reader's receive while it waits: an intermediate async method would allocate on every wait
    // that suspends, so the socket is the reader's value task source and continues on the wake-up itself.
    private ManualResetValueTaskSourceCore<IceReceiveResult> _receive = new()
    {
        RunContinuationsAsynchronously = false,
    };
    private Memory<byte> _receiveBuffer;
    private CancellationToken _receiveToken;
    private ConfiguredValueTaskAwaitable<bool>.ConfiguredValueTaskAwaiter _wake;

    public EcnUdpSocket(Socket socket)
    {
        _socket = socket;
        // ! A bound socket has a local end point.
        LocalEndPoint = (IPEndPoint)socket.LocalEndPoint!;
        _socket.Blocking = true;
        _datagrams = NativeDatagrams.Of(socket);
        _woken = Woken;

        _recvThread = new Thread(ReceiveLoop)
        {
            IsBackground = true,
            Name = string.Create(CultureInfo.InvariantCulture, $"ice-recv {LocalEndPoint}"),
        };
        _recvThread.Start();
    }

    public IPEndPoint LocalEndPoint { get; }

    public ValueTask SendAsync(
        ReadOnlyMemory<byte> data,
        IPEndPoint destination,
        IpMarking marking,
        CancellationToken cancellationToken = default
    )
    {
        // Synchronous send keeps the socket in blocking mode (a managed async send would flip it non-blocking and
        // break the blocking native receive). UDP sendto does not block in practice for datagrams this size.
        try
        {
            _datagrams.Send(data.Span, destination, marking.Value);
        }
        catch (SocketException)
        {
            // A datagram to an unreachable/invalid candidate is expendable: ICE connectivity checks routinely
            // probe addresses that turn out to be unroutable. The managed socket discards these via a faulted
            // fire-and-forget task; surfacing them synchronously would tear down the check loop instead.
        }
        catch (ObjectDisposedException)
        {
            // Socket closed during shutdown; the receive side surfaces disposal to the reader.
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IceReceiveResult> ReceiveAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken
    )
    {
        if (TryTake(buffer.Span, out IceReceiveResult result))
        {
            return new ValueTask<IceReceiveResult>(result);
        }

        _receive.Reset();
        _receiveBuffer = buffer;
        _receiveToken = cancellationToken;
        Wait();
        return new ValueTask<IceReceiveResult>(this, _receive.Version);
    }

    IceReceiveResult IValueTaskSource<IceReceiveResult>.GetResult(short token)
    {
        _receiveBuffer = default;
        return _receive.GetResult(token);
    }

    ValueTaskSourceStatus IValueTaskSource<IceReceiveResult>.GetStatus(short token) =>
        _receive.GetStatus(token);

    void IValueTaskSource<IceReceiveResult>.OnCompleted(
        Action<object?> continuation,
        object? state,
        short token,
        ValueTaskSourceOnCompletedFlags flags
    ) => _receive.OnCompleted(continuation, state, token, flags);

    public void Dispose()
    {
        _stopping = true;
        _datagrams.Dispose();
        _socket.Dispose();

        // Queued datagrams go back to the pool; a reader sees the socket closed.
        lock (_queue)
        {
            _completed = true;
            for (; _count > 0; _count--, _head = (_head + 1) % Queued)
            {
                ArrayPool<byte>.Shared.Return(_queue[_head].Buffer);
                _queue[_head] = default;
            }
        }

        _arrived.Signal();
    }

    // Waits for the next datagram, which a wake-up that found the queue empty again (one dropped as the
    // queue overflowed) waits for once more.
    private void Wait()
    {
        while (true)
        {
            ValueTask<bool> wake;
            try
            {
                wake = _arrived.WaitAsync(_receiveToken);
            }
            catch (OperationCanceledException exception)
            {
                _receive.SetException(exception);
                return;
            }

            if (!wake.IsCompleted)
            {
                _wake = wake.ConfigureAwait(false).GetAwaiter();
                _wake.UnsafeOnCompleted(_woken);
                return;
            }

            if (Take(wake.ConfigureAwait(false).GetAwaiter()))
            {
                return;
            }
        }
    }

    private void Woken()
    {
        if (!Take(_wake))
        {
            Wait();
        }
    }

    // Completes the receive from a finished wake-up: the datagram taken, or the wake-up's or socket's
    // fault; false when the queue was empty after all.
    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "Called once the wake-up has completed: its result is there."
    )]
    [SuppressMessage(
        "Usage",
        "VSTHRD002",
        Justification = "Called once the wake-up has completed: its result is there."
    )]
    private bool Take(ConfiguredValueTaskAwaitable<bool>.ConfiguredValueTaskAwaiter wake)
    {
        try
        {
            _ = wake.GetResult();
            if (!TryTake(_receiveBuffer.Span, out IceReceiveResult result))
            {
                return false;
            }

            _receive.SetResult(result);
        }
        catch (Exception exception)
            when (exception is OperationCanceledException or ObjectDisposedException)
        {
            _receive.SetException(exception);
        }

        return true;
    }

    private bool TryTake(Span<byte> buffer, out IceReceiveResult result)
    {
        Received item;
        lock (_queue)
        {
            if (_count == 0)
            {
                result = default;
                return _completed ? throw new ObjectDisposedException(nameof(EcnUdpSocket)) : false;
            }

            item = _queue[_head];
            _queue[_head] = default;
            _head = (_head + 1) % Queued;
            _count--;
        }

        int len = Math.Min(item.Length, buffer.Length);
        item.Buffer.AsSpan(0, len).CopyTo(buffer);
        ArrayPool<byte>.Shared.Return(item.Buffer);
        result = new IceReceiveResult(len, item.RemoteEndPoint, item.TrafficClass);
        return true;
    }

    private void Enqueue(Received item)
    {
        byte[]? dropped = null;
        lock (_queue)
        {
            if (_completed)
            {
                dropped = item.Buffer;
            }
            else
            {
                if (_count == Queued)
                {
                    dropped = _queue[_head].Buffer;
                    _head = (_head + 1) % Queued;
                    _count--;
                }

                _queue[(_head + _count) % Queued] = item;
                _count++;
            }
        }

        if (dropped is not null)
        {
            ArrayPool<byte>.Shared.Return(dropped);
        }

        _arrived.Signal();
    }

    // No more datagrams come; the reader takes what is queued, then sees the socket closed.
    private void Complete()
    {
        lock (_queue)
        {
            _completed = true;
        }

        _arrived.Signal();
    }

    private void ReceiveLoop()
    {
        // Arrival times drive the jitter buffer and congestion control, so a queued datagram is a wrong one.
        MediaThreads.Raise();
        int consecutiveErrors = 0;
        while (!_stopping)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(MaxDatagram);
            if (!TryReceive(rented, out ReceivedDatagram datagram))
            {
                ArrayPool<byte>.Shared.Return(rented);

                // One ICMP error is a dead candidate; errors without end are a dead socket.
                if (_stopping || ++consecutiveErrors >= MaxConsecutiveErrors)
                {
                    break;
                }

                continue;
            }

            consecutiveErrors = 0;
            if (datagram is { Length: > 0, Sender: { } sender })
            {
                Enqueue(new Received(rented, datagram.Length, sender, datagram.TrafficClass));
            }
            else
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        Complete();
    }

    private bool TryReceive(byte[] buffer, out ReceivedDatagram datagram)
    {
        try
        {
            return _datagrams.TryReceive(buffer, out datagram);
        }
        catch (ObjectDisposedException)
        {
            // Deliberately not logged: the socket was closed, which the reader sees.
            _stopping = true;
            datagram = default;
            return false;
        }
    }

    private readonly record struct Received(
        byte[] Buffer,
        int Length,
        IPEndPoint RemoteEndPoint,
        byte TrafficClass
    );
}
