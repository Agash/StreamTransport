using System.Collections.Immutable;
using System.Globalization;
using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Media;
using Vortice.Vulkan;
using PipeWireFormat = PipeWire.NET.Media.PixelFormat;
using PipeWireFrame = PipeWire.NET.Media.VideoFrame;
using PixelFormat = Agash.StreamTransport.Media.PixelFormat;
using VideoFrame = Agash.StreamTransport.Media.VideoFrame;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>What a <see cref="PipeWireVideoSource"/> captures.</summary>
public sealed record PipeWireVideoSourceOptions
{
    /// <summary>The node to capture, by id; null lets the session manager choose.</summary>
    public uint? TargetNodeId { get; init; }

    /// <summary>The node to capture, by name or serial; null lets the session manager choose.</summary>
    public string? TargetObject { get; init; }

    /// <summary>
    /// End the stream when its node goes away, rather than letting the daemon attach it to another:
    /// frames from somewhere else are worse than none for a source that names what it reads.
    /// </summary>
    public bool StayWithTheSource { get; init; } = true;

    /// <summary>The size to ask for; producers of other sizes still connect.</summary>
    public VideoSize PreferredSize { get; init; } = new(1920, 1080);

    /// <summary>The frame rate to ask for.</summary>
    public int PreferredFrameRate { get; init; } = 30;

    /// <summary>The GPU to share buffers on; null for the first that can.</summary>
    public GpuIdentity? Device { get; init; }

    /// <summary>The name the capture has in the graph.</summary>
    public string NodeName { get; init; } = "StreamTransport video capture";
}
