using System.Collections.Immutable;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Agash.StreamTransport.WebRtc.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// The default <see cref="INetworkMonitor"/>: the system announces each change, and only then are the interfaces
/// read. <see cref="INetworkMonitor.NetworksChanged"/> is raised when an operational interface or one of its
/// addresses differs: a move to another Wi-Fi network keeps the interface and changes the address.
/// </summary>
/// <param name="logger">The logging; none when null.</param>
public sealed partial class NetworkChangeMonitor(ILogger<NetworkChangeMonitor>? logger = null)
    : INetworkMonitor
{
    private readonly ILogger _logger = logger ?? NullLogger<NetworkChangeMonitor>.Instance;
    private readonly Lock _gate = new();
    private ImmutableArray<NetworkPathInfo> _current = [];
    private IDisposable? _changes;
    private bool _started;

    /// <inheritdoc/>
    public event EventHandler<ImmutableArray<NetworkPathInfo>>? NetworksChanged;

    /// <inheritdoc/>
    public ImmutableArray<NetworkPathInfo> Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <inheritdoc/>
    public void Start()
    {
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            try
            {
                _changes = AddressChanges.Listen(Refresh, _logger);
            }
            catch (Win32Exception exception)
            {
                LogNotListening(exception);
            }

            // Read once the changes are heard; one that comes meanwhile waits for the lock.
            _current = Snapshot();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            _changes?.Dispose();
            _changes = null;
        }
    }

    private static ImmutableArray<NetworkPathInfo> Snapshot()
    {
        NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
        ImmutableArray<NetworkPathInfo>.Builder operational =
            ImmutableArray.CreateBuilder<NetworkPathInfo>(all.Length);
        foreach (NetworkInterface ni in all)
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            operational.Add(
                new NetworkPathInfo(
                    ni.Id,
                    ni.Name,
                    Classify(ni.NetworkInterfaceType),
                    [
                        .. ni.GetIPProperties()
                            .UnicastAddresses.Select(static a => a.Address)
                            .Where(IsUsable),
                    ]
                )
            );
        }

        operational.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
        return operational.DrainToImmutable();
    }

    // An IPv6 address cannot be bound until duplicate address detection has cleared it (RFC 4862 section 5.4).
    // Listing it before would hide the moment it becomes usable.
    private static bool IsUsable(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.AddressFamily == AddressFamily.InterNetwork;
        }

        try
        {
            using Socket probe = new(
                AddressFamily.InterNetworkV6,
                SocketType.Dgram,
                ProtocolType.Udp
            );
            probe.Bind(new IPEndPoint(address, 0));
            return true;
        }
        catch (SocketException)
        {
            // Deliberately not logged: the system reports the address again once it is usable.
            return false;
        }
    }

    private static NetworkAdapterType Classify(NetworkInterfaceType type) =>
        type switch
        {
            NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx => NetworkAdapterType.Ethernet,
            NetworkInterfaceType.Wireless80211 => NetworkAdapterType.Wifi,
            NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 =>
                NetworkAdapterType.Cellular,
            NetworkInterfaceType.Loopback => NetworkAdapterType.Loopback,
            _ => NetworkAdapterType.Other,
        };

    private void Refresh()
    {
        ImmutableArray<NetworkPathInfo> snapshot;
        bool changed;
        lock (_gate)
        {
            if (!_started)
            {
                return;
            }

            snapshot = Snapshot();
            changed = !snapshot.AsSpan().SequenceEqual(_current.AsSpan());
            if (changed)
            {
                _current = snapshot;
            }
        }

        if (changed)
        {
            NetworksChanged?.Invoke(this, snapshot);
        }
    }

    [LoggerMessage(
        1218,
        LogLevel.Warning,
        "Network changes cannot be watched; a connection recovers once its path stops answering."
    )]
    private partial void LogNotListening(Exception exception);
}
