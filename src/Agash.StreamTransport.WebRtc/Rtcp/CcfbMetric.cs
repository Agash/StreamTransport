using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>Per-packet arrival metric in an RFC 8888 feedback report (R bit, 2-bit ECN, 13-bit arrival-time offset).</summary>
/// <param name="Received">Whether the packet was received.</param>
/// <param name="Ecn">The echoed 2-bit ECN mark.</param>
/// <param name="ArrivalTimeOffset">Arrival time before the Report Timestamp, in units of 1/1024 s (13 bits); 0x1FFF = unknown.</param>
public readonly record struct CcfbMetric(bool Received, byte Ecn, ushort ArrivalTimeOffset);
