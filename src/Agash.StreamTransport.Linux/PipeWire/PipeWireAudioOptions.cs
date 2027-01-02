namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>Where a PipeWire audio stream connects.</summary>
public sealed record PipeWireAudioOptions
{
    /// <summary>Gets or initializes the node to connect to, by id; null lets the session manager choose.</summary>
    public uint? TargetNodeId { get; init; }

    /// <summary>Gets or initializes the node to connect to, by name or serial; null lets the session manager choose.</summary>
    public string? TargetObject { get; init; }

    /// <summary>
    /// Gets or initializes a value indicating whether the session manager routes the stream. Off leaves it unlinked, for an application that links
    /// it deliberately.
    /// </summary>
    public bool AutoConnect { get; init; } = true;

    /// <summary>Gets or initializes the name the stream has in the graph.</summary>
    public string NodeName { get; init; } = "StreamTransport audio";

    /// <summary>
    /// Gets or initializes a value indicating whether a source captures what an output plays, through its monitor, instead of an input. With no
    /// target the session manager picks the default output. A sink plays as usual.
    /// </summary>
    public bool CaptureOutput { get; init; }

    /// <summary>
    /// Gets or initializes a value indicating whether a sink appears as a microphone of its name, with what is played into it
    /// as its sound, and is not heard. Applications choose it as they choose any microphone, so it has no target. A source
    /// captures as usual.
    /// </summary>
    public bool Microphone { get; init; }
}
