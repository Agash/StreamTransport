using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Windows.Spout;

/// <summary>How a <see cref="SpoutVideoSource"/> receives.</summary>
public sealed record SpoutVideoSourceOptions
{
    /// <summary>Gets or initializes the sender to receive; null follows Spout's active sender.</summary>
    public string? SenderName { get; init; }

    /// <summary>Gets or initializes the GPU to receive on, which must be the sender's; null for the system's default GPU.</summary>
    public GpuIdentity? Adapter { get; init; }

    /// <summary>Gets or initializes a value indicating whether to wait for the sender's frame event, for senders that signal one.</summary>
    public bool WaitForFrameSync { get; init; }
}
