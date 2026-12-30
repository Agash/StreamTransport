using System.Collections.Immutable;
using System.Globalization;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Graph;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>Received video published as a PipeWire node, for OBS or any other client to link.</summary>
/// <param name="connection">The shared daemon connection.</param>
/// <param name="loggerFactory">Where outputs log.</param>
public sealed class PipeWireVideoOutputProvider(
    PipeWireConnection connection,
    ILoggerFactory? loggerFactory = null
) : IVideoOutputProvider
{
    /// <inheritdoc/>
    public string Name => "pipewire";

    /// <inheritdoc/>
    public async ValueTask<IVideoOutput> CreateAsync(
        string name,
        CancellationToken cancellationToken
    )
    {
        (PipeWireContext context, _) = await connection
            .GetAsync(cancellationToken)
            .ConfigureAwait(false);

        // Left for the consumer to link rather than routed by the session manager.
        PipeWireVideoSink sink = new(
            context,
            name,
            new PipeWireVideoSinkOptions { AutoConnect = false },
            loggerFactory
        );
        return new VideoOutput(sink, Name, name);
    }
}
