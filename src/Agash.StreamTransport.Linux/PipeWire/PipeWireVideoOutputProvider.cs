using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>Received video published as a PipeWire node, for OBS or any other client to link.</summary>
/// <param name="connection">The shared daemon connection.</param>
/// <param name="loggerFactory">Where the provider and its outputs log.</param>
public sealed partial class PipeWireVideoOutputProvider(
    PipeWireConnection connection,
    ILoggerFactory? loggerFactory = null
) : IVideoOutputProvider
{
    private readonly ILogger _logger = (
        loggerFactory ?? NullLoggerFactory.Instance
    ).CreateLogger<PipeWireVideoOutputProvider>();

    /// <inheritdoc/>
    public string Name => "pipewire";

    /// <inheritdoc/>
    /// <remarks>Ready when the daemon answers.</remarks>
    public async ValueTask<VideoOutputState> GetStateAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
        {
            return VideoOutputState.NotPossible(VideoOutputReason.SystemNotSupported);
        }

        try
        {
            _ = await connection.GetAsync(cancellationToken).ConfigureAwait(false);
            return VideoOutputState.Ready;
        }
        catch (Exception exception)
            when (exception
                    is PipeWireException
                        or IOException
                        or InvalidOperationException
                        or TimeoutException
                        or DllNotFoundException
                        or EntryPointNotFoundException
            )
        {
            LogNoDaemon(exception);
            return VideoOutputState.NeedsSetup(VideoOutputReason.ServiceUnavailable);
        }
    }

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

    [LoggerMessage(2580, LogLevel.Information, "PipeWire cannot be reached.")]
    private partial void LogNoDaemon(Exception exception);
}
