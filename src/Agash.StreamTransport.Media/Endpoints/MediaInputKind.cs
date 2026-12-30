using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What an input is, which decides which inputs of different providers can stand in for each other.</summary>
public enum MediaInputKind
{
    /// <summary>A camera, a USB capture card or an HDMI receiver.</summary>
    Camera,

    /// <summary>Another application's output: OBS, VTube Studio, a game, shared over Spout, Syphon or PipeWire.</summary>
    Application,

    /// <summary>A screen or window capture.</summary>
    Screen,

    /// <summary>A stream on the network, such as NDI.</summary>
    Network,

    /// <summary>A microphone or line input.</summary>
    Microphone,

    /// <summary>What an audio output plays.</summary>
    Loopback,

    /// <summary>A generated signal, such as a test pattern or a test tone.</summary>
    Generated,

    /// <summary>Anything else.</summary>
    Other,
}
