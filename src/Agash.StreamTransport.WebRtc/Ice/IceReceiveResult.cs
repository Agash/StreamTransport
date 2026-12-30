using System.Net;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>The outcome of an <see cref="IIceSocket"/> receive: the bytes read and who sent them.</summary>
public readonly record struct IceReceiveResult(
    int Length,
    IPEndPoint RemoteEndPoint,
    byte TrafficClass = 0
)
{
    /// <summary>Gets the ECN codepoint the datagram arrived with: the traffic class's lower two bits.</summary>
    public byte Ecn => (byte)(TrafficClass & 0x03);
}
