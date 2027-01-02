using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Spout;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Windows;

/// <summary>Received video published as a Spout sender.</summary>
/// <param name="loggerFactory">Where outputs log.</param>
public sealed class SpoutVideoOutputProvider(ILoggerFactory? loggerFactory = null)
    : IVideoOutputProvider
{
    /// <inheritdoc/>
    public string Name => "spout";

    /// <inheritdoc/>
    public ValueTask<VideoOutputState> GetStateAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(
            OperatingSystem.IsWindows()
                ? VideoOutputState.Ready
                : VideoOutputState.NotPossible(VideoOutputReason.SystemNotSupported)
        );

    /// <inheritdoc/>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    public ValueTask<IVideoOutput> CreateAsync(string name, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IVideoOutput>(
            new VideoOutput(new SpoutVideoSink(name, loggerFactory: loggerFactory), Name, name)
        );
}
