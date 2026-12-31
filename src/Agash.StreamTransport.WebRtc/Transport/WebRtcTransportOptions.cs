using System.Collections.Immutable;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>Per-session settings of the WebRTC transport.</summary>
public sealed record WebRtcTransportOptions : MediaTransportOptions
{
    /// <summary>Initializes a new instance of the <see cref="WebRtcTransportOptions"/> class: options with every setting at its default.</summary>
    public WebRtcTransportOptions() { }

    /// <summary>Initializes a new instance of the <see cref="WebRtcTransportOptions"/> class: the WebRTC options for transport-neutral ones, every neutral setting carried over.</summary>
    /// <param name="options">The neutral options.</param>
    public WebRtcTransportOptions(MediaTransportOptions options)
        : base(options) { }

    /// <summary>
    /// Gets or initializes ICE's pacing and timeouts, for full control; null derives them from
    /// <see cref="MediaTransportOptions.PathFailover"/>, or uses libwebrtc's values without it.
    /// </summary>
    public IceTimings? IceTimings { get; init; }

    /// <summary>
    /// Gets or initializes which candidates ICE gathers. <see cref="IceTransportPolicy.Relay"/> sends only through the TURN
    /// servers, which keeps this side's addresses from the peer.
    /// </summary>
    public IceTransportPolicy IceTransportPolicy { get; init; } = IceTransportPolicy.All;

    /// <summary>
    /// Gets or initializes the local addresses ICE uses, the preferred first: interface names, literal addresses, or
    /// <c>ipv4</c>/<c>ipv6</c>. An address that matches none is left out; empty takes every usable address.
    /// </summary>
    public ImmutableArray<string> LocalAddressPreferences { get; init; } = [];

    /// <summary>Gets or initializes a value indicating whether loopback candidates are gathered, for peers on one host.</summary>
    public bool IncludeLoopbackCandidates { get; init; }

    /// <summary>
    /// Gets or initializes where ICE gets its local addresses and binds its sockets: the host's UDP stack when null. A network
    /// of another kind, or one a test simulates, plugs in here.
    /// </summary>
    public IIceSocketFactory? SocketFactory { get; init; }

    /// <inheritdoc cref="PeerConnectionOptions.Cryptex"/>
    public bool Cryptex { get; init; } = true;

    /// <inheritdoc cref="PeerConnectionOptions.EncryptHeaderExtensions"/>
    public bool EncryptHeaderExtensions { get; init; }

    /// <inheritdoc cref="PeerConnectionOptions.NetworkPriority"/>
    public NetworkPriority NetworkPriority { get; init; } = NetworkPriority.Medium;

    /// <inheritdoc cref="PeerConnectionOptions.PathMtu"/>
    public PathMtuOptions? PathMtu { get; init; } = new();

    /// <inheritdoc cref="PeerConnectionOptions.CircuitBreaker"/>
    public CircuitBreakerOptions? CircuitBreaker { get; init; }

    /// <inheritdoc cref="PeerConnectionOptions.Recovery"/>
    public RecoveryPolicyOptions Recovery { get; init; } = new();
}
