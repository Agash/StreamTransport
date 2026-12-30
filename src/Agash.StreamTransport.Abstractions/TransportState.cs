using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>Where a transport's connection stands.</summary>
public enum TransportState
{
    /// <summary>Not started.</summary>
    New,

    /// <summary>Negotiating and establishing the path.</summary>
    Connecting,

    /// <summary>Media can flow.</summary>
    Connected,

    /// <summary>The path was lost; the transport is trying to recover it.</summary>
    Disconnected,

    /// <summary>The connection could not be established or recovered.</summary>
    Failed,

    /// <summary>Closed.</summary>
    Closed,
}
