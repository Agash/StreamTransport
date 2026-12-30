using System.Net;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// The serialized addresses of the destinations a socket last sent to: the managed send otherwise serializes
/// an endpoint into a new <see cref="SocketAddress"/> for every datagram. Sends come from any thread.
/// </summary>
internal sealed class DestinationCache
{
    private const int Entries = 8;

    private readonly Lock _gate = new();
    private readonly (IPEndPoint Endpoint, SocketAddress Address)[] _entries = new (
        IPEndPoint,
        SocketAddress
    )[Entries];
    private int _next;

    /// <summary>The address of a destination.</summary>
    /// <param name="destination">The destination.</param>
    /// <returns>Its serialized address, which is not changed.</returns>
    public SocketAddress Of(IPEndPoint destination)
    {
        lock (_gate)
        {
            foreach ((IPEndPoint endpoint, SocketAddress known) in _entries)
            {
                if (destination.Equals(endpoint))
                {
                    return known;
                }
            }

            SocketAddress address = destination.Serialize();
            _entries[_next] = (destination, address);
            _next = (_next + 1) % Entries;
            return address;
        }
    }
}
