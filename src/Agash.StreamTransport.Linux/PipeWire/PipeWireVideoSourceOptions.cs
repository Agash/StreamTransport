using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>What a <see cref="PipeWireVideoSource"/> captures.</summary>
public sealed record PipeWireVideoSourceOptions
{
    /// <summary>Gets or initializes the node to capture, by id; null lets the session manager choose.</summary>
    public uint? TargetNodeId { get; init; }

    /// <summary>Gets or initializes the node to capture, by name or serial; null lets the session manager choose.</summary>
    public string? TargetObject { get; init; }

    /// <summary>
    /// Gets or initializes a value indicating whether the stream ends when its node goes away, rather than letting the daemon attach it to another:
    /// frames from somewhere else are worse than none for a source that names what it reads.
    /// </summary>
    public bool StayWithTheSource { get; init; } = true;

    /// <summary>Gets or initializes the size to ask for; producers of other sizes still connect.</summary>
    public VideoSize PreferredSize { get; init; } = new(1920, 1080);

    /// <summary>Gets or initializes the frame rate to ask for.</summary>
    public int PreferredFrameRate { get; init; } = 30;

    /// <summary>Gets or initializes the GPU to share buffers on; null for the first that can.</summary>
    public GpuIdentity? Device { get; init; }

    /// <summary>Gets or initializes the name the capture has in the graph.</summary>
    public string NodeName { get; init; } = "StreamTransport video capture";
}
