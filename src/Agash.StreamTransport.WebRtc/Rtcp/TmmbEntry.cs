using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>One TMMBR or TMMBN entry (RFC 5104 section 4.2.1.1).</summary>
/// <param name="Ssrc">The stream a request limits, or the owner of a bounding-set entry.</param>
/// <param name="BitsPerSecond">The maximum bit rate.</param>
/// <param name="Overhead">The per-packet overhead counted in it, in bytes.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TmmbEntry(uint Ssrc, long BitsPerSecond, int Overhead);
