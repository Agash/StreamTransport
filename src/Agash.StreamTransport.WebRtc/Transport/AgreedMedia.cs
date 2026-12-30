using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>What the connection's descriptions agreed, for the session and for the transport's streams.</summary>
/// <param name="Media">The media as the session sees it.</param>
/// <param name="Video">The video section's codec, when video was agreed.</param>
/// <param name="Audio">The audio section's codec, when audio was agreed.</param>
internal sealed record AgreedMedia(NegotiatedMedia Media, AgreedTrack? Video, AgreedTrack? Audio);
