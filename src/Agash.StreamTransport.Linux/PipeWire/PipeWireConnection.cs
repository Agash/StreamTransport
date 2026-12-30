using System.Collections.Immutable;
using System.Globalization;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Graph;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>
/// One connection to the PipeWire daemon and its graph, started on first use and shared by every
/// PipeWire input and output a host makes through its providers.
/// </summary>
public sealed class PipeWireConnection : IAsyncDisposable
{
    private readonly ILoggerFactory _loggers;
    private readonly SemaphoreSlim _start = new(1, 1);
    private PipeWireContext? _context;
    private PipeWireRegistry? _registry;

    /// <summary>A connection, made on first use.</summary>
    /// <param name="loggerFactory">Where the connection logs.</param>
    public PipeWireConnection(ILoggerFactory? loggerFactory = null) =>
        _loggers = loggerFactory ?? NullLoggerFactory.Instance;

    /// <summary>The started context and the graph it sees.</summary>
    /// <param name="cancellationToken">Cancels connecting.</param>
    /// <returns>The context and registry.</returns>
    public async Task<(PipeWireContext Context, PipeWireRegistry Registry)> GetAsync(
        CancellationToken cancellationToken
    )
    {
        if (_context is { } ready && _registry is { } graph)
        {
            return (ready, graph);
        }

        await _start.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_context is null)
            {
                PipeWireContext context = new("streamtransport", _loggers);
                await context.StartAsync(cancellationToken).ConfigureAwait(false);
                PipeWireRegistry registry = new(context);
                await registry
                    .WaitForInitialEnumerationAsync(cancellationToken)
                    .ConfigureAwait(false);
                (_context, _registry) = (context, registry);
            }

            return (_context, _registry!);
        }
        finally
        {
            _ = _start.Release();
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_registry is { } registry)
        {
            await registry.DisposeAsync().ConfigureAwait(false);
        }

        if (_context is { } context)
        {
            await context.DisposeAsync().ConfigureAwait(false);
        }

        _start.Dispose();
    }
}
