using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Agash.StreamTransport.WebRtc.Turn;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// Gathers relayed candidates: allocates on every TURN server in the background, once per address family the server
/// resolves to, and keeps off a server that refused for as long as its refusal asks.
/// </summary>
/// <param name="time">The clock.</param>
/// <param name="metrics">The instruments.</param>
/// <param name="logger">The agent's logger.</param>
internal sealed partial class RelayGatherer(
    TimeProvider time,
    WebRtcMetrics metrics,
    ILogger logger
)
{
    private readonly long _origin = time.GetTimestamp();
    private readonly Lock _gate = new();
    private readonly List<TurnServer> _servers = [];

    // Servers not to allocate on again before the time given (RFC 8656 section 7.4).
    private readonly Dictionary<TurnServer, TimeSpan> _holds = [];
    private int _pending;

    /// <summary>Raised when one server's allocations have all settled.</summary>
    public event EventHandler? Settled;

    /// <summary>Gets a value indicating whether an allocation is outstanding.</summary>
    public bool IsGathering => Volatile.Read(ref _pending) != 0;

    private TimeSpan Now => time.GetElapsedTime(_origin);

    /// <summary>Adds a server to allocate on.</summary>
    /// <param name="server">The server and its credentials.</param>
    public void Add(TurnServer server)
    {
        lock (_gate)
        {
            _servers.Add(server);
        }
    }

    /// <summary>Allocates on every server that is not held off.</summary>
    /// <param name="served">The servers to leave out, which have a relay already.</param>
    /// <param name="allocated">Takes each allocation, which is the taker's from then on.</param>
    /// <param name="cancellationToken">Ends the allocations under way.</param>
    public void Start(
        IReadOnlySet<TurnServer> served,
        Action<TurnAllocation> allocated,
        CancellationToken cancellationToken
    )
    {
        (TurnServer Server, TimeSpan Until)[] servers;
        lock (_gate)
        {
            servers =
            [
                .. _servers
                    .Where(s => !served.Contains(s))
                    .Select(s => (s, _holds.GetValueOrDefault(s))),
            ];
        }

        foreach ((TurnServer server, TimeSpan until) in servers)
        {
            if (until > Now)
            {
                LogHeld(logger, server.Host, until - Now);
                continue;
            }

            _ = Interlocked.Increment(ref _pending);
            _ = GatherAsync(server, allocated, cancellationToken);
        }
    }

    // RFC 8656 section 7.4: how long a refusal keeps the client off the server. A mismatch that
    // survived three client ports keeps it off two minutes, a full server one minute; refused
    // credentials, a forbidden or malformed request and an unsupported family or transport are not
    // retried, as nothing this agent can change would make them succeed.
    private static TimeSpan? HoldFor(int code) =>
        code switch
        {
            437 => TimeSpan.FromMinutes(2),
            486 or 508 => TimeSpan.FromMinutes(1),
            400 or 401 or 403 or 440 or 441 or 442 => Timeout.InfiniteTimeSpan,
            _ => null,
        };

    private static string TransportName(TurnTransport transport) =>
        transport switch
        {
            TurnTransport.Udp => "udp",
            TurnTransport.Tcp => "tcp",
            _ => "tls",
        };

    [LoggerMessage(
        EventId = 1112,
        Level = LogLevel.Warning,
        Message = "TURN server {Server} did not resolve"
    )]
    private static partial void LogUnresolved(ILogger logger, Exception exception, string server);

    [LoggerMessage(
        EventId = 1113,
        Level = LogLevel.Warning,
        Message = "TURN allocation on {Server} at {Endpoint} failed; no relayed candidate from it"
    )]
    private static partial void LogFailed(
        ILogger logger,
        Exception exception,
        string server,
        IPEndPoint endpoint
    );

    [LoggerMessage(
        EventId = 1187,
        Level = LogLevel.Information,
        Message = "TURN server {Server} refused an allocation earlier; not asking it again for {Remaining}"
    )]
    private static partial void LogHeld(ILogger logger, string server, TimeSpan remaining);

    private async Task GatherAsync(
        TurnServer server,
        Action<TurnAllocation> allocated,
        CancellationToken cancellationToken
    )
    {
        try
        {
            // One allocation per address family, IPv6 first.
            IPAddress[] addresses = await ResolveAsync(server, cancellationToken)
                .ConfigureAwait(false);
            await Task.WhenAll(
                    addresses
                        .Where(static a =>
                            a.AddressFamily
                                is AddressFamily.InterNetworkV6
                                    or AddressFamily.InterNetwork
                        )
                        .GroupBy(static a => a.AddressFamily)
                        .OrderByDescending(static g => g.Key == AddressFamily.InterNetworkV6)
                        .Select(g =>
                            AllocateAsync(
                                server,
                                new IPEndPoint(g.First(), server.Port),
                                allocated,
                                cancellationToken
                            )
                        )
                )
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: the agent stopped.
        }
        finally
        {
            _ = Interlocked.Decrement(ref _pending);
            Settled?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<IPAddress[]> ResolveAsync(
        TurnServer server,
        CancellationToken cancellationToken
    )
    {
        if (IPAddress.TryParse(server.Host, out IPAddress? literal))
        {
            return [literal];
        }

        try
        {
            return await Dns.GetHostAddressesAsync(server.Host, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SocketException exception)
        {
            LogUnresolved(logger, exception, server.Host);
            return [];
        }
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The taker owns the allocation from the moment it is handed over."
    )]
    private async Task AllocateAsync(
        TurnServer server,
        IPEndPoint endpoint,
        Action<TurnAllocation> allocated,
        CancellationToken cancellationToken
    )
    {
        try
        {
            TurnAllocation allocation = await TurnAllocation
                .AllocateAsync(server, endpoint, time, logger, cancellationToken)
                .ConfigureAwait(false);
            Count(server, "allocated");
            allocated(allocation);
        }
        catch (TurnException exception)
        {
            Count(server, "refused");
            LogFailed(logger, exception, server.Host, endpoint);
            if (HoldFor(exception.Code) is { } hold)
            {
                lock (_gate)
                {
                    _holds[server] =
                        hold == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : Now + hold;
                }
            }
        }
        catch (Exception exception)
            when (exception is SocketException or IOException or AuthenticationException)
        {
            Count(server, "unreachable");
            LogFailed(logger, exception, server.Host, endpoint);
        }
    }

    private void Count(TurnServer server, string outcome) =>
        metrics.TurnAllocations.Add(
            1,
            WebRtcMetrics.Transport(TransportName(server.Transport)),
            WebRtcMetrics.Outcome(outcome)
        );
}
