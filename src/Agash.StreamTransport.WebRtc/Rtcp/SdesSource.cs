using System.Runtime.InteropServices;
using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>One source an SDES packet describes, with the media section it sends for, when it names one.</summary>
/// <param name="Ssrc">The source.</param>
/// <param name="Mid">Its section's identification-tag (RFC 9143 section 15.1), or default for none.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SdesSource(uint Ssrc, RtpMid Mid = default);
