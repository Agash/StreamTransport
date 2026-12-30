using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Direct3D12;
using Agash.StreamTransport.Windows.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spout2.NET;

namespace Agash.StreamTransport.Windows.Spout;

/// <summary>How a <see cref="SpoutVideoSource"/> receives.</summary>
public sealed record SpoutVideoSourceOptions
{
    /// <summary>The sender to receive; null follows Spout's active sender.</summary>
    public string? SenderName { get; init; }

    /// <summary>The GPU to receive on, which must be the sender's; null for the system's default GPU.</summary>
    public GpuIdentity? Adapter { get; init; }

    /// <summary>Wait for the sender's frame event, for senders that signal one.</summary>
    public bool WaitForFrameSync { get; init; }
}
