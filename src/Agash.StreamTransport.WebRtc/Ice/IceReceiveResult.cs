using System.Collections.Immutable;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>The outcome of an <see cref="IIceSocket"/> receive: the bytes read and who sent them.</summary>
public readonly record struct IceReceiveResult(
    int Length,
    IPEndPoint RemoteEndPoint,
    byte TrafficClass = 0
)
{
    /// <summary>The ECN codepoint the datagram arrived with: the traffic class's lower two bits.</summary>
    public byte Ecn => (byte)(TrafficClass & 0x03);
}
