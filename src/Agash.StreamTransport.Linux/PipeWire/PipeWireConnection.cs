using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Graph;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>
/// One connection to the PipeWire daemon and its graph, started on first use and shared by every
/// PipeWire input and output a host makes through its providers.
/// </summary>
/// <param name="loggerFactory">Where the connection logs.</param>
public sealed class PipeWireConnection(ILoggerFactory? loggerFactory = null) : IAsyncDisposable
{
    [SuppressMessage("Usage", "CA2213", Justification = "The host owns its logger factory.")]
    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;
    private readonly SemaphoreSlim _start = new(1, 1);
    private PipeWireContext? _context;
    private PipeWireRegistry? _registry;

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
                (_context, _registry) = await OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            // ! Opened together with the context.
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

    // A connection that could not be opened leaves nothing behind, so the next try starts clean.
    private async Task<(PipeWireContext Context, PipeWireRegistry Registry)> OpenAsync(
        CancellationToken cancellationToken
    )
    {
        PipeWireContext context = new("streamtransport", _loggers);
        PipeWireRegistry? registry = null;
        try
        {
            await context.StartAsync(cancellationToken).ConfigureAwait(false);
            registry = new PipeWireRegistry(context);
            await registry.WaitForInitialEnumerationAsync(cancellationToken).ConfigureAwait(false);
            return (context, registry);
        }
        catch
        {
            if (registry is not null)
            {
                await registry.DisposeAsync().ConfigureAwait(false);
            }

            await context.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
