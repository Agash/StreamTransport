using System.Collections.Immutable;
using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Media;
using PipeWirePlane = PipeWire.NET.Media.VideoPlane;
using PixelFormat = Agash.StreamTransport.Media.PixelFormat;
using VideoFrame = Agash.StreamTransport.Media.VideoFrame;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>Where a <see cref="PipeWireVideoSink"/> publishes.</summary>
public sealed record PipeWireVideoSinkOptions
{
    /// <summary>The node to publish into, by id; null leaves routing to the session manager.</summary>
    public uint? TargetNodeId { get; init; }

    /// <summary>
    /// Let the session manager route the node. Off publishes it unlinked, for an application or
    /// consumer that links it deliberately. A node of GPU frames is always left to its consumer to link.
    /// </summary>
    public bool AutoConnect { get; init; } = true;

    /// <summary>The frame rate the node announces.</summary>
    public int FrameRate { get; init; } = 30;
}
