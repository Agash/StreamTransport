using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Threading.Channels;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// An in-memory datagram network: <see cref="IIceSocket"/>s that route datagrams to each other by
/// endpoint, so an <see cref="IceAgent"/> runs without real sockets.
/// </summary>
internal sealed class InMemoryIceNetwork
{
    private readonly ConcurrentDictionary<IPEndPoint, FakeSocket> _sockets = new();
    private readonly Lock _gate = new();
    private int _nextPort = 50_000;

    /// <summary>Gets or sets decides which datagrams the network loses: true drops one.</summary>
    public Func<IPEndPoint, IPEndPoint, byte[], bool>? Drop { get; set; }

    /// <summary>
    /// Gets or sets what the network does to a datagram's ECN codepoint on the way, given the datagram: a middlebox that
    /// clears or rewrites it, or a test that records it. The codepoint arrives as sent when null.
    /// </summary>
    public Func<byte[], EcnCodepoint, EcnCodepoint>? Remark { get; set; }

    /// <summary>Gets or sets sees each datagram's DSCP as it is sent, given the datagram.</summary>
    public Action<byte[], DiffServCodepoint>? Marked { get; set; }

    /// <summary>Gets or sets what a send waits for before it reads its datagram, as one over a full TCP connection does.</summary>
    public Func<ReadOnlyMemory<byte>, Task>? Hold { get; set; }

    /// <summary>A socket factory that offers <paramref name="addresses"/> as this agent's local interfaces.</summary>
    public IIceSocketFactory Factory(params IPAddress[] addresses) =>
        new FakeFactory(this, () => addresses);

    /// <summary>
    /// A socket factory whose local interfaces are whatever <paramref name="addresses"/> returns when asked,
    /// so a test can bring interfaces up and take them down.
    /// </summary>
    public IIceSocketFactory Factory(Func<IEnumerable<IPAddress>> addresses) =>
        new FakeFactory(this, addresses);

    /// <summary>The endpoints bound on an address so far.</summary>
    public IReadOnlyList<IPEndPoint> BoundOn(IPAddress address) =>
        [.. _sockets.Keys.Where(endpoint => endpoint.Address.Equals(address))];

    /// <summary>A task that completes when the socket bound on the endpoint is closed.</summary>
    public Task WhenClosed(IPEndPoint endpoint) =>
        _sockets.TryGetValue(endpoint, out FakeSocket? socket) ? socket.Closed : Task.CompletedTask;

    /// <summary>Puts a datagram on a socket as if it arrived from <paramref name="from"/>.</summary>
    public void Inject(IPEndPoint from, IPEndPoint to, byte[] data) =>
        Deliver(from, to, data, default);

    private void Deliver(IPEndPoint from, IPEndPoint to, byte[] data, IpMarking marking)
    {
        Marked?.Invoke(data, marking.DiffServ);
        if (Drop?.Invoke(from, to, data) == true)
        {
            return;
        }

        if (_sockets.TryGetValue(to, out FakeSocket? destination))
        {
            EcnCodepoint ecn = Remark?.Invoke(data, marking.Ecn) ?? marking.Ecn;
            destination.Enqueue(from, data, (marking with { Ecn = ecn }).Value);
        }
    }

    private IPEndPoint Bind(FakeSocket socket, IPAddress address)
    {
        int port;
        lock (_gate)
        {
            port = _nextPort++;
        }

        var endpoint = new IPEndPoint(address, port);
        _sockets[endpoint] = socket;
        return endpoint;
    }

    private sealed class FakeFactory(
        InMemoryIceNetwork network,
        Func<IEnumerable<IPAddress>> addresses
    ) : IIceSocketFactory
    {
        public EcnSupport Ecn => EcnSupport.SetRead;

        public IEnumerable<IPAddress> GetLocalAddresses(bool includeLoopback) => addresses();

        public bool TryBind(IPAddress address, [NotNullWhen(true)] out IIceSocket? socket)
        {
            socket = new FakeSocket(network, address);
            return true;
        }
    }

    private sealed class FakeSocket : IIceSocket
    {
        private readonly InMemoryIceNetwork _network;
        private readonly Channel<(IPEndPoint From, byte[] Data, byte TrafficClass)> _rx =
            Channel.CreateUnbounded<(IPEndPoint, byte[], byte)>(
                new UnboundedChannelOptions { SingleReader = true }
            );

        private readonly TaskCompletionSource _closed = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public FakeSocket(InMemoryIceNetwork network, IPAddress address)
        {
            _network = network;
            LocalEndPoint = network.Bind(this, address);
        }

        public IPEndPoint LocalEndPoint { get; }

        public Task Closed => _closed.Task;

        public async ValueTask SendAsync(
            ReadOnlyMemory<byte> data,
            IPEndPoint destination,
            IpMarking marking,
            CancellationToken cancellationToken = default
        )
        {
            if (_network.Hold is { } hold)
            {
                await hold(data).ConfigureAwait(false);
            }

            _network.Deliver(LocalEndPoint, destination, data.ToArray(), marking);
        }

        public async ValueTask<IceReceiveResult> ReceiveAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken
        )
        {
            IPEndPoint from;
            byte[] data;
            byte trafficClass;
            try
            {
                (from, data, trafficClass) = await _rx
                    .Reader.ReadAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ChannelClosedException exception)
            {
                // As a closed socket does.
                throw new ObjectDisposedException(nameof(FakeSocket), exception);
            }

            data.CopyTo(buffer.Span);
            return new IceReceiveResult(data.Length, from, trafficClass);
        }

        public void Enqueue(IPEndPoint from, byte[] data, byte trafficClass) =>
            _rx.Writer.TryWrite((from, data, trafficClass));

        // Closing unbinds, as a socket does: the address no longer receives on this port.
        public void Dispose()
        {
            _ = _network._sockets.TryRemove(LocalEndPoint, out _);
            _ = _rx.Writer.TryComplete();
            _ = _closed.TrySetResult();
        }
    }
}
