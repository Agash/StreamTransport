using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>
/// The consumers connected to a source: hands them its frames, and has the source run while there are any. A source
/// keeps one of these and says how it starts and stops; the rules every source has to follow are kept here.
/// </summary>
/// <remarks>
/// <para>
/// Once a connection is disposed its consumer is called no more; a call it is in is waited for, unless the consumer
/// disconnects from inside that call.
/// </para>
/// <para>
/// The source is started, changed and stopped by one thread at a time, and never by the one that is delivering a
/// frame: a consumer that connects or disconnects inside its call has that done right after, on the thread pool. So
/// stopping may wait for the source's thread to end.
/// </para>
/// </remarks>
/// <typeparam name="TConsumer">What is connected.</typeparam>
/// <typeparam name="TWanted">What a consumer asks of the source.</typeparam>
public abstract class FrameConsumers<TConsumer, TWanted> : IDisposable
    where TConsumer : class
{
    private readonly Action<ImmutableArray<TWanted>> _run;
    private readonly Action<Exception> _failed;
    private readonly Action? _close;

    // Guards what is connected.
    private readonly Lock _gate = new();

    // Held while a frame is delivered. A consumer that connects or disconnects in its call enters it again.
    private readonly Lock _delivery = new();

    // Held while the source is started, changed or stopped.
    private readonly Lock _running = new();
    private ImmutableArray<Connection> _connections = [];
    private bool _disposed;
    private bool _closed;

    private protected FrameConsumers(
        Action<ImmutableArray<TWanted>> run,
        Action<Exception> failed,
        Action? close
    )
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(failed);
        _run = run;
        _failed = failed;
        _close = close;
    }

    /// <summary>A call of one consumer.</summary>
    /// <typeparam name="TState">The type of what the call needs.</typeparam>
    /// <param name="state">What the call needs.</param>
    /// <param name="consumer">The consumer.</param>
    /// <param name="wanted">What it asked for.</param>
    private protected delegate void Delivery<TState>(
        in TState state,
        TConsumer consumer,
        TWanted wanted
    )
        where TState : allows ref struct;

    /// <summary>Disconnects every consumer and stops the source for good.</summary>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Disconnects every consumer and stops the source for good.</summary>
    /// <param name="disposing">Whether this is a call of <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connections = [];
        }

        Changed();
    }

    /// <summary>Connects a consumer, and starts or changes the source for it.</summary>
    /// <param name="consumer">The consumer.</param>
    /// <param name="wanted">What it asks for.</param>
    /// <returns>The connection.</returns>
    private protected IDisposable Connect(TConsumer consumer, TWanted wanted)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        Connection connection = new(this, consumer, wanted);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _connections = _connections.Add(connection);
        }

        try
        {
            Changed();
            return connection;
        }
        catch
        {
            // The source did not start: the consumer it was started for is not left behind.
            Disconnect(connection);
            throw;
        }
    }

    /// <summary>Calls each consumer for a frame. One that fails does not keep it from the others.</summary>
    /// <typeparam name="TState">What the call needs, the frame for one.</typeparam>
    /// <param name="state">What the call needs.</param>
    /// <param name="deliver">The call.</param>
    private protected void Deliver<TState>(in TState state, Delivery<TState> deliver)
        where TState : allows ref struct
    {
        lock (_delivery)
        {
            foreach (Connection connection in _connections)
            {
                // One consumer may disconnect another in its call.
                if (connection.IsDisposed)
                {
                    continue;
                }

                try
                {
                    deliver(in state, connection.Consumer, connection.Wanted);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    _failed(exception);
                }
            }
        }
    }

    private void Disconnect(Connection connection)
    {
        lock (_gate)
        {
            _connections = _connections.Remove(connection);
        }

        Changed(rethrow: false);
        lock (_delivery)
        {
            // The frame being delivered was the last.
        }
    }

    // Brings the source in line with what is connected.
    private void Changed(bool rethrow = true)
    {
        if (_delivery.IsHeldByCurrentThread)
        {
            _ = ThreadPool.UnsafeQueueUserWorkItem(
                static consumers => consumers.Apply(rethrow: false),
                this,
                preferLocal: false
            );
            return;
        }

        Apply(rethrow);
    }

    private void Apply(bool rethrow)
    {
        lock (_running)
        {
            if (_closed)
            {
                return;
            }

            ImmutableArray<TWanted> wanted;
            bool disposed;
            lock (_gate)
            {
                wanted = [.. _connections.Select(static c => c.Wanted)];
                disposed = _disposed;
            }

            try
            {
                _run(wanted);
            }
            catch (Exception exception) when (!rethrow && exception is not OutOfMemoryException)
            {
                _failed(exception);
            }

            if (disposed)
            {
                _closed = true;
                _close?.Invoke();
            }
        }
    }

    private sealed class Connection(
        FrameConsumers<TConsumer, TWanted> consumers,
        TConsumer consumer,
        TWanted wanted
    ) : IDisposable
    {
        private int _disposed;

        public TConsumer Consumer { get; } = consumer;

        public TWanted Wanted { get; } = wanted;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                consumers.Disconnect(this);
            }
        }
    }
}
