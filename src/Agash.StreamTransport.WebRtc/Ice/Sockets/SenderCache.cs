using System.Net;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// The addresses a socket last received from, raw and parsed: nearly every datagram comes from a peer that
/// sent one just before, and parsing builds an address and an endpoint each time. Only the thread that
/// receives uses it.
/// </summary>
/// <param name="ipv6">Whether the socket is an IPv6 one, which decides the addresses' layout.</param>
internal sealed class SenderCache(bool ipv6)
{
    // The last few senders, newest first: ICE keeps checking other candidate pairs while media flows on
    // one, so datagrams alternate between a handful of addresses.
    private const int Entries = 4;

    private readonly int _length = NativeSocketAddress.LengthOf(ipv6);
    private readonly byte[] _raw = new byte[Entries * NativeSocketAddress.LengthOf(ipv6)];
    private readonly IPEndPoint?[] _endpoints = new IPEndPoint?[Entries];

    /// <summary>The endpoint of a native address.</summary>
    /// <param name="address">The address as the system wrote it.</param>
    /// <returns>The endpoint, the same object while datagrams keep coming from it.</returns>
    public IPEndPoint Resolve(ReadOnlySpan<byte> address)
    {
        ReadOnlySpan<byte> raw = address[.._length];
        int found = 0;
        while (found < Entries && (_endpoints[found] is null || !raw.SequenceEqual(RawOf(found))))
        {
            found++;
        }

        // ! The search ended on an entry that is set.
        IPEndPoint endpoint =
            found < Entries ? _endpoints[found]! : NativeSocketAddress.Read(raw, ipv6);

        // To the front: a lasting sender stays first, the oldest falls off the end.
        for (int i = Math.Min(found, Entries - 1); i > 0; i--)
        {
            _endpoints[i] = _endpoints[i - 1];
            RawOf(i - 1).CopyTo(RawOf(i));
        }

        _endpoints[0] = endpoint;
        raw.CopyTo(RawOf(0));
        return endpoint;
    }

    private Span<byte> RawOf(int entry) => _raw.AsSpan(entry * _length, _length);
}
