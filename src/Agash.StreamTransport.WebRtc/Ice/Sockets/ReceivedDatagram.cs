using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>A datagram that arrived.</summary>
/// <param name="Length">Its length; zero for one that was larger than the buffer.</param>
/// <param name="TrafficClass">Its DSCP and ECN codepoint; zero when the system reported none.</param>
/// <param name="Sender">Who sent it.</param>
internal readonly record struct ReceivedDatagram(int Length, byte TrafficClass, IPEndPoint? Sender);
