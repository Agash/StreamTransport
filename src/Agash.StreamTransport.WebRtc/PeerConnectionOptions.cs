using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Turn;

namespace Agash.StreamTransport.WebRtc;

/// <summary>Configuration for a <see cref="PeerConnection"/>.</summary>
public sealed class PeerConnectionOptions
{
    /// <summary>
    /// Gets or initializes a value indicating whether RTP header extensions and CSRCs travel encrypted (Cryptex, RFC 9335): this side says it
    /// receives them (<c>a=cryptex</c>), and sends them so once the peer says it does in every section.
    /// Keeps capture times, levels and MIDs from the path. On by default.
    /// </summary>
    public bool Cryptex { get; init; } = true;

    /// <summary>
    /// Gets or initializes the priority media is marked with (RFC 8837): audio expedited and video assured forwarding from
    /// <see cref="NetworkPriority.Medium"/> up, which Wi-Fi maps to its voice and video access categories;
    /// <see cref="NetworkPriority.Low"/> marks nothing. Linux and macOS mark each packet; Windows marks the
    /// flow through qWAVE, with the DSCP its traffic type gets. Medium by default.
    /// </summary>
    public NetworkPriority NetworkPriority { get; init; } = NetworkPriority.Medium;

    /// <summary>
    /// Gets or initializes a value indicating whether to offer the capture time, video timing and audio level encrypted one by one (RFC 6904), for
    /// peers that encrypt elements but not whole blocks. Whatever this says, an offer of encrypted elements
    /// is answered and read (RFC 8834 section 5.2.2); a packet sent as Cryptex is never also encrypted this
    /// way (RFC 9335 section 5). Off by default, as Cryptex covers every extension.
    /// </summary>
    public bool EncryptHeaderExtensions { get; init; }

    /// <summary>
    /// Gets or initializes the least time between regular RTCP reports (RFC 4585 section 3.5.3's T_rr_interval): the RTCP
    /// schedule scales with the session's members and bandwidth (RFC 3550 section 6.3), and under RTP/AVPF
    /// its minimum is 0, so this bounds how often full reports go out; feedback packets do not wait for it.
    /// One second by default; zero leaves the RFC 3550 schedule alone. RFC 8083 section 4.1 asks for no more
    /// than 4 s, so the peer's RTCP timeout does not end the session first.
    /// </summary>
    public TimeSpan RegularRtcpInterval
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TimeSpan.FromSeconds(4));
            field = value;
        }
    } = TimeSpan.FromSeconds(1);

    /// <summary>Gets or initializes the RFC 8083 circuit breakers' tunables; the RFC's defaults when null.</summary>
    public Adaptation.CircuitBreakerOptions? CircuitBreaker { get; init; }

    /// <summary>
    /// Gets or initializes path MTU discovery (RFC 8899): media starts at the base size and grows to what the path is found to
    /// carry, probing with padded RTX packets the peer acknowledges in its congestion-control feedback. It
    /// runs on a sending connection with a congestion controller, RTX and that feedback agreed; null keeps
    /// media at the base size of the defaults.
    /// </summary>
    public Adaptation.PathMtuOptions? PathMtu { get; init; } = new();

    /// <summary>Gets or initializes the media lines to negotiate (offerer side); the answerer mirrors the remote offer.</summary>
    public ImmutableArray<MediaLine> Media { get; init; } = [];

    /// <summary>
    /// Gets or initializes the payload formats that decide whether an offered codec matches one of this endpoint's, beyond
    /// the encoding name and clock rate (an H.264 profile, say).
    /// </summary>
    public RtpPayloadFormatRegistry PayloadFormats { get; init; } =
        RtpPayloadFormatRegistry.BuiltIn;

    /// <summary>
    /// Gets or initializes where ICE gets its sockets; UDP on this host's addresses, ranked by
    /// <see cref="LocalAddressPreferences"/>, when null. An embedder supplies its own to put ICE on a
    /// transport of its choosing; tests supply an in-memory network.
    /// </summary>
    public IIceSocketFactory? SocketFactory { get; init; }

    /// <summary>Gets or initializes STUN servers to gather server-reflexive candidates from.</summary>
    public ImmutableArray<IPEndPoint> StunServers { get; init; } = [];

    /// <summary>Gets or initializes TURN servers to allocate relayed candidates on.</summary>
    public ImmutableArray<TurnServer> TurnServers { get; init; } = [];

    /// <summary>Gets or initializes which candidates ICE gathers; <see cref="IceTransportPolicy.Relay"/> sends only through TURN.</summary>
    public IceTransportPolicy IceTransportPolicy { get; init; } = IceTransportPolicy.All;

    /// <summary>Gets or initializes a value indicating whether loopback candidates are included (for same-host tests). Off by default.</summary>
    public bool IncludeLoopback { get; init; }

    /// <summary>
    /// Gets or initializes restricts ICE host-candidate gathering to local addresses matching at least one of these selectors. Each
    /// selector is a NIC name, a literal IP address, or the keyword <c>ipv4</c>/<c>ipv6</c> (case-insensitive).
    /// Empty (the default) gathers every usable address. Pinning a family on both peers forces that family for
    /// the link; pinning NIC names (e.g. the two cellular modems on an IRL field uplink) keeps gathering off
    /// unwanted interfaces such as Wi-Fi.
    /// </summary>
    public ImmutableArray<string> LocalAddressPreferences { get; init; } = [];

    /// <summary>
    /// Gets or initializes how loss repair is planned when FlexFEC is negotiated: the FEC group size follows the path's loss,
    /// round trip and the media's frame size.
    /// </summary>
    public RecoveryPolicyOptions Recovery { get; init; } = new();

    /// <summary>
    /// Gets or initializes a value indicating whether retransmissions and FEC repairs go over a second valid path, on another interface than the
    /// media's, when one is up: a loss burst on one modem is repaired over the other. Those packets stay
    /// out of the media path's congestion control, as a second path's do in multipath QUIC. Off by
    /// default; the IRL profile turns it on.
    /// </summary>
    public bool RepairOverStandby { get; init; }

    /// <summary>Gets or initializes ICE's pacing and timeouts; libwebrtc's values when null.</summary>
    public IceTimings? IceTimings { get; init; }

    /// <summary>
    /// Gets or initializes how long the receiver holds a frame before playing it, when known, so the recovery policy stops
    /// retransmitting on a round trip too long to make it in time and repairs with FEC instead.
    /// </summary>
    public TimeSpan? PlayoutBudget { get; init; }
}
