namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>This endpoint's repairs: of which media, on which SSRC, under which payload type.</summary>
/// <param name="ProtectedSsrc">The media SSRC protected.</param>
/// <param name="FecSsrc">The SSRC repairs go on.</param>
/// <param name="PayloadType">The negotiated flexfec payload type.</param>
/// <param name="Window">The repair window the peer agreed to.</param>
internal sealed record FecSender(
    uint ProtectedSsrc,
    uint FecSsrc,
    byte PayloadType,
    TimeSpan Window
);
