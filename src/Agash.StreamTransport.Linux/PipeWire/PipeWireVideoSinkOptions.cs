namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>Where a <see cref="PipeWireVideoSink"/> publishes.</summary>
public sealed record PipeWireVideoSinkOptions
{
    /// <summary>Gets or initializes the node to publish into, by id; null leaves routing to the session manager.</summary>
    public uint? TargetNodeId { get; init; }

    /// <summary>
    /// Gets or initializes a value indicating whether the session manager routes the node. Off publishes it unlinked, for an application or
    /// consumer that links it deliberately. A node of GPU frames is always left to its consumer to link.
    /// </summary>
    public bool AutoConnect { get; init; } = true;

    /// <summary>Gets or initializes the frame rate the node announces.</summary>
    public int FrameRate { get; init; } = 30;
}
