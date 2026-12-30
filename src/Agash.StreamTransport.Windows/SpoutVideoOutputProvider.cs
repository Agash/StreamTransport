using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Spout;
using Agash.StreamTransport.Windows.Wasapi;
using Microsoft.Extensions.Logging;
using Spout2.NET;

namespace Agash.StreamTransport.Windows;

/// <summary>Received video published as a Spout sender.</summary>
/// <param name="loggerFactory">Where outputs log.</param>
public sealed class SpoutVideoOutputProvider(ILoggerFactory? loggerFactory = null)
    : IVideoOutputProvider
{
    /// <inheritdoc/>
    public string Name => "spout";

    /// <inheritdoc/>
    public ValueTask<IVideoOutput> CreateAsync(string name, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IVideoOutput>(
            new VideoOutput(new SpoutVideoSink(name, loggerFactory: loggerFactory), Name, name)
        );
}
