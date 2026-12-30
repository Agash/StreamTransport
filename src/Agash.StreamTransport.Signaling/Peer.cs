using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Signaling;

/// <summary>One connected peer in a room: its id, role, and the link the router pushes messages down.</summary>
internal sealed record Peer(PeerId Id, PeerRole Role, ISignalingPeerTransport Transport)
{
    public PeerInfo Info => new(Id, Role);
}
