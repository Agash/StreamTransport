using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Signaling;

/// <summary>
/// The default in-memory <see cref="ISignalingRouter"/>. One instance backs a whole host; bind it to a
/// transport (the relay's WebSocket endpoint or a SignalR hub) by creating one session per connection
/// via <see cref="Connect"/>. Stateless beyond the room registry, so it is safe to register as a
/// singleton.
/// </summary>
public sealed class SignalingRouter : ISignalingRouter
{
    private readonly RoomRegistry _rooms;
    private readonly IIceServerProvider _iceServers;
    private readonly ILogger _logger;
    private readonly SignalingMetrics _metrics;

    /// <summary>Initializes a new instance of the <see cref="SignalingRouter"/> class: create a router. ICE servers handed to joining peers come from <paramref name="iceServers"/>.</summary>
    /// <param name="iceServers">
    /// Supplies the ICE servers advertised in each <see cref="WelcomeMessage"/>. Pass a STUN or external
    /// TURN provider; when null, peers are told no ICE servers and rely on host-candidate connectivity.
    /// </param>
    /// <param name="loggerFactory">The logging; none when null.</param>
    /// <param name="meterFactory">
    /// Where the metrics' meter comes from (<see cref="SignalingDiagnostics.MeterName"/>); a meter of the
    /// router's own when null.
    /// </param>
    /// <param name="timeProvider">The clock unused rooms expire by; the system's when null.</param>
    public SignalingRouter(
        IIceServerProvider? iceServers = null,
        ILoggerFactory? loggerFactory = null,
        IMeterFactory? meterFactory = null,
        TimeProvider? timeProvider = null
    )
    {
        _iceServers = iceServers ?? EmptyIceServerProvider.Instance;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<SignalingRouter>();
        _metrics = SignalingMetrics.For(meterFactory);
        _rooms = new RoomRegistry(_logger, _metrics, timeProvider ?? TimeProvider.System);
    }

    /// <inheritdoc/>
    public RoomCode CreateRoom() => _rooms.Create().Code;

    /// <inheritdoc/>
    public ISignalingSession Connect(ISignalingPeerTransport transport) =>
        new RouterSession(_rooms, _iceServers, transport, _logger, _metrics);

    private sealed class EmptyIceServerProvider : IIceServerProvider
    {
        public static readonly EmptyIceServerProvider Instance = new();

        public ImmutableArray<IceServer> GetIceServersForPeer() => [];
    }
}
