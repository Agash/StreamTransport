using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// The mobility coordinator: it watches the host's network interfaces (via
/// <see cref="INetworkMonitor"/>) and, when they change - a Wi-Fi↔cellular transition, a modem reconnect, a
/// default-route flip - tells every active connection to re-probe and fail over its path, proactively rather
/// than waiting for consent to time out. It owns no transport; connections register a recovery callback while
/// they are live. Reactive consent-loss recovery still runs inside each <see cref="PeerConnection"/>; this is
/// the fast, proactive trigger on top.
/// </summary>
/// <param name="monitor">Reports the network changes; the caller disposes it.</param>
/// <param name="logger">The logging; none when null.</param>
public sealed partial class MobilityEngine(
    INetworkMonitor monitor,
    ILogger<MobilityEngine>? logger = null
) : IDisposable
{
    private readonly ILogger _logger = logger ?? NullLogger<MobilityEngine>.Instance;
    private readonly ConcurrentDictionary<Registration, byte> _recoverers = new();
    private readonly Lock _gate = new();
    private bool _started;

    /// <summary>
    /// Register a recovery callback (typically <see cref="PeerConnection.TriggerNetworkRecovery"/>), invoked
    /// on every network change. Dispose the returned token when the connection goes away.
    /// </summary>
    public IDisposable Register(Action onNetworkChange)
    {
        ArgumentNullException.ThrowIfNull(onNetworkChange);
        var registration = new Registration(this, onNetworkChange);
        _recoverers[registration] = 0;

        // Start monitoring lazily on the first registration.
        lock (_gate)
        {
            if (!_started)
            {
                _started = true;
                monitor.NetworksChanged += OnNetworksChanged;
                monitor.Start();
            }
        }

        return registration;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_started)
            {
                monitor.NetworksChanged -= OnNetworksChanged;
                _started = false;
            }
        }

        _recoverers.Clear();
    }

    private void OnNetworksChanged(object? sender, ImmutableArray<NetworkPathInfo> paths)
    {
        foreach (Registration registration in _recoverers.Keys)
        {
            registration.InvokeSafely();
        }
    }

    [LoggerMessage(
        1213,
        LogLevel.Warning,
        "A connection could not start recovering after a network change."
    )]
    private partial void LogRecoveryFailed(Exception exception);

    private sealed class Registration(MobilityEngine owner, Action callback) : IDisposable
    {
        public void InvokeSafely()
        {
            try
            {
                callback();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // One connection's failure must not keep the others from recovering.
                owner.LogRecoveryFailed(exception);
            }
        }

        public void Dispose() => owner._recoverers.TryRemove(this, out _);
    }
}
