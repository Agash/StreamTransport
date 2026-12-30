using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>One packet a transport feedback packet reports: its transport-wide sequence number and arrival.</summary>
/// <param name="Sequence">The transport-wide sequence number.</param>
/// <param name="ArrivalMicros">
/// When it arrived on the receiver's clock, in microseconds, at the feedback's 250 µs resolution; null
/// when it was not received.
/// </param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TransportPacketArrival(ushort Sequence, long? ArrivalMicros);
