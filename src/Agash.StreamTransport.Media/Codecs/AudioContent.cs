using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What the audio is, so an encoder can pick its modes.</summary>
public enum AudioContent
{
    /// <summary>Music or mixed programme audio: full band.</summary>
    Music,

    /// <summary>Speech: voice-band modes where the codec has them.</summary>
    Speech,
}
