using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc;

/// <summary>A local stream's new SSRC after a collision with the peer's (RFC 3550 section 8.2).</summary>
/// <param name="Previous">The SSRC it had.</param>
/// <param name="Current">The SSRC it has now.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct LocalSsrcChange(uint Previous, uint Current);
