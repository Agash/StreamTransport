namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>The peer's repairs: of which media, on which SSRC.</summary>
/// <param name="ProtectedSsrc">The peer's media SSRC its repairs protect.</param>
/// <param name="FecSsrc">The SSRC its repairs arrive on.</param>
internal sealed record FecReceiver(uint ProtectedSsrc, uint FecSsrc);
