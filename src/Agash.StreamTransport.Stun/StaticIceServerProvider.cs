using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Agash.StreamTransport.Stun;

/// <summary>Hands every joining peer the same fixed set of ICE servers.</summary>
/// <remarks>
/// Use this for STUN-only deployments, or to advertise a TURN server that issues long-lived static
/// credentials. For coturn with a shared secret (ephemeral, time-limited credentials), use
/// <see cref="CoturnSharedSecretIceServerProvider"/> instead.
/// </remarks>
public sealed class StaticIceServerProvider(ImmutableArray<IceServer> iceServers)
    : IIceServerProvider
{
    private readonly ImmutableArray<IceServer> _iceServers = iceServers;

    /// <summary>Advertise only the given STUN URLs (no TURN).</summary>
    public static StaticIceServerProvider Stun(params ImmutableArray<string> stunUrls) =>
        new([new IceServer(stunUrls)]);

    /// <inheritdoc/>
    public ImmutableArray<IceServer> GetIceServersForPeer() => _iceServers;
}
