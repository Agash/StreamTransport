using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Agash.StreamTransport.WebRtc.Ice.Sockets;
using Agash.StreamTransport.WebRtc.Turn;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// Gathers relayed candidates: allocates on every TURN server in the background, once per address family the server
/// resolves to and per link of this host that reaches it (RFC 8445 section 5.1.1.2), and keeps off a server that
/// refused for as long as its refusal asks.
/// </summary>
/// <param name="linksToward">
/// The links that reach a server, the system's own choice first, without those of the addresses given.
/// </param>
/// <param name="time">The clock.</param>
/// <param name="metrics">The instruments.</param>
/// <param name="logger">The agent's logger.</param>
internal sealed partial class RelayGatherer(
    Func<IPEndPoint, IReadOnlySet<IPAddress>, IReadOnlyList<LocalLink>> linksToward,
    TimeProvider time,
    WebRtcMetrics metrics,
    ILogger logger
)
{
    /// <summary>
    /// How long the system's own choice of link is alone, so that it gets the relay of a server with room for one.
    /// </summary>
    public static readonly TimeSpan HeadStart = TimeSpan.FromSeconds(1);

    private readonly long _origin = time.GetTimestamp();
    private readonly Lock _gate = new();
    private readonly List<TurnServer> _servers = [];

    // Servers not to allocate on again before the time given (RFC 8656 section 7.4).
    private readonly Dictionary<TurnServer, TimeSpan> _holds = [];
    private readonly HashSet<(TurnServer Server, IPAddress Address, int Generation)> _underway = [];
    private int _pending;

    /// <summary>Raised when one server gave a relay for each address family, or none of its allocations will.</summary>
    public event EventHandler? Settled;

    private enum Outcome
    {
        Allocated,
        Refused,
        Unreachable,
        Canceled,
    }

    /// <summary>
    /// Gets a value indicating whether a server's first relay is outstanding. Those of the other links follow as they
    /// come, so a link that leads nowhere does not hold gathering up.
    /// </summary>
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

    /// <summary>Allocates on every server that is not held off, over each link that has no relay there.</summary>
    /// <param name="served">The addresses each server has a relay for already.</param>
    /// <param name="generation">The ICE generation the relays are for; one that is under way is not asked for twice.</param>
    /// <param name="allocated">Takes each allocation, which is the taker's from then on.</param>
    /// <param name="cancellationToken">Ends the allocations under way.</param>
    public void Start(
        ILookup<TurnServer, IPAddress> served,
        int generation,
        Action<TurnAllocation> allocated,
        CancellationToken cancellationToken
    )
    {
        (TurnServer Server, TimeSpan Until)[] servers;
        lock (_gate)
        {
            servers = [.. _servers.Select(s => (s, _holds.GetValueOrDefault(s)))];
        }

        foreach ((TurnServer server, TimeSpan until) in servers)
        {
            if (until > Now)
            {
                LogHeld(logger, server.Host, until - Now);
                continue;
            }

            _ = Interlocked.Increment(ref _pending);
            _ = GatherAsync(server, [.. served[server]], generation, allocated, cancellationToken);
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
        Message = "TURN allocation on {Server} at {Endpoint} from {Address} failed; no relayed candidate from it"
    )]
    private static partial void LogFailed(
        ILogger logger,
        Exception exception,
        string server,
        IPEndPoint endpoint,
        IPAddress address
    );

    [LoggerMessage(
        EventId = 1200,
        Level = LogLevel.Information,
        Message = "A further link, from {Address}, got no relay on TURN server {Server} at {Endpoint}: {Reason}"
    )]
    private static partial void LogFurtherFailed(
        ILogger logger,
        string server,
        IPEndPoint endpoint,
        IPAddress address,
        string reason
    );

    [LoggerMessage(
        EventId = 1201,
        Level = LogLevel.Warning,
        Message = "No link of this host that may be used has a route to TURN server {Server} at {Endpoint}"
    )]
    private static partial void LogNoRoute(ILogger logger, string server, IPEndPoint endpoint);

    [LoggerMessage(
        EventId = 1187,
        Level = LogLevel.Information,
        Message = "TURN server {Server} refused an allocation earlier; not asking it again for {Remaining}"
    )]
    private static partial void LogHeld(ILogger logger, string server, TimeSpan remaining);

    private async Task GatherAsync(
        TurnServer server,
        HashSet<IPAddress> served,
        int generation,
        Action<TurnAllocation> allocated,
        CancellationToken cancellationToken
    )
    {
        try
        {
            // One address per family, IPv6 first.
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
                            AllocateOnLinksAsync(
                                server,
                                new IPEndPoint(g.First(), server.Port),
                                served,
                                generation,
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

    // Ends with the first relay; the links that are still at it hand theirs over when they have it.
    private async Task AllocateOnLinksAsync(
        TurnServer server,
        IPEndPoint endpoint,
        HashSet<IPAddress> served,
        int generation,
        Action<TurnAllocation> allocated,
        CancellationToken cancellationToken
    )
    {
        IReadOnlyList<LocalLink> links = linksToward(endpoint, served);
        if (links.Count == 0)
        {
            if (!served.Any(a => a.AddressFamily == endpoint.AddressFamily))
            {
                LogNoRoute(logger, server.Host, endpoint);
            }

            return;
        }

        // Where a relay exists already, every link is a further one.
        bool isFirst = served.Count == 0;
        Task<Outcome> first = AllocateAsync(links[0], isFirst);
        if (links.Count > 1)
        {
            _ = await Task.WhenAny(first, Task.Delay(HeadStart, time, cancellationToken))
                .ConfigureAwait(false);
            if (first.IsCompleted && await first.ConfigureAwait(false) == Outcome.Refused)
            {
                return; // The server's answer holds for this host, whichever link asks.
            }
        }

        Task<Outcome>[] all =
        [
            first,
            .. links.Skip(1).Select(link => AllocateAsync(link, isFirst: false)),
        ];
        await foreach (
            Task<Outcome> done in Task.WhenEach(all)
                .WithCancellation(cancellationToken)
                .ConfigureAwait(false)
        )
        {
            if (await done.ConfigureAwait(false) == Outcome.Allocated)
            {
                return;
            }
        }

        Task<Outcome> AllocateAsync(LocalLink link, bool isFirst) =>
            this.AllocateAsync(
                server,
                endpoint,
                link,
                isFirst,
                generation,
                allocated,
                cancellationToken
            );
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The taker owns the allocation from the moment it is handed over."
    )]
    private async Task<Outcome> AllocateAsync(
        TurnServer server,
        IPEndPoint endpoint,
        LocalLink link,
        bool isFirst,
        int generation,
        Action<TurnAllocation> allocated,
        CancellationToken cancellationToken
    )
    {
        (TurnServer, IPAddress, int) request = (server, link.Address, generation);
        lock (_gate)
        {
            if (!_underway.Add(request))
            {
                return Outcome.Canceled;
            }
        }

        try
        {
            TurnAllocation allocation = await TurnAllocation
                .AllocateAsync(server, endpoint, link, time, logger, cancellationToken)
                .ConfigureAwait(false);
            Count(server, "allocated");
            allocated(allocation);
            return Outcome.Allocated;
        }
        catch (TurnException exception)
        {
            Count(server, "refused");
            LogFailure(exception);
            if (HoldFor(exception.Code) is not { } hold)
            {
                return Outcome.Unreachable;
            }

            lock (_gate)
            {
                _holds[server] = hold == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : Now + hold;
            }

            return Outcome.Refused;
        }
        catch (Exception exception)
            when (exception is SocketException or IOException or AuthenticationException)
        {
            Count(server, "unreachable");
            LogFailure(exception);
            return Outcome.Unreachable;
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: the agent stopped.
            return Outcome.Canceled;
        }
        finally
        {
            lock (_gate)
            {
                _ = _underway.Remove(request);
            }
        }

        void LogFailure(Exception exception)
        {
            if (isFirst)
            {
                LogFailed(logger, exception, server.Host, endpoint, link.Address);
            }
            else
            {
                LogFurtherFailed(logger, server.Host, endpoint, link.Address, exception.Message);
            }
        }
    }

    private void Count(TurnServer server, string outcome) =>
        metrics.TurnAllocations.Add(
            1,
            WebRtcMetrics.Transport(TransportName(server.Transport)),
            WebRtcMetrics.Outcome(outcome)
        );
}
