using System.Net;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>Handles a datagram the ICE agent received.</summary>
/// <param name="datagram">The datagram, borrowed for the call.</param>
public delegate void IceDatagramHandler(in IceDatagram datagram);
