using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// What a session sends and where what it receives goes. A session sends what has a source and receives
/// what has a sink; at least one of the four is needed.
/// </summary>
public sealed record MediaEndpoints
{
    /// <summary>The video to send.</summary>
    public IVideoSource? VideoSource { get; init; }

    /// <summary>The audio to send.</summary>
    public IAudioSource? AudioSource { get; init; }

    /// <summary>Where received video goes.</summary>
    public IVideoSink? VideoSink { get; init; }

    /// <summary>Where received audio goes.</summary>
    public IAudioSink? AudioSink { get; init; }

    /// <summary>What sent video passes through between the encoder and the packetizer.</summary>
    public IEncodedVideoTransform? VideoSendTransform { get; init; }

    /// <summary>What received video passes through between the depacketizer and the decoder.</summary>
    public IEncodedVideoTransform? VideoReceiveTransform { get; init; }

    /// <summary>Whether the endpoints send or receive video.</summary>
    public bool HasVideo => VideoSource is not null || VideoSink is not null;

    /// <summary>Whether the endpoints send or receive audio.</summary>
    public bool HasAudio => AudioSource is not null || AudioSink is not null;
}
