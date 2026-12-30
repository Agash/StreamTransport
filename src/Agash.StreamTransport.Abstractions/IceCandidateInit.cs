namespace Agash.StreamTransport;

/// <summary>An ICE candidate exchanged during connectivity establishment.</summary>
/// <param name="Candidate">The candidate string.</param>
/// <param name="SdpMid">The media stream identification, if any.</param>
/// <param name="SdpMLineIndex">The media line index, if any.</param>
public readonly record struct IceCandidateInit(
    string Candidate,
    string? SdpMid,
    int? SdpMLineIndex
);
