using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>Makes the transport for each session.</summary>
public interface IMediaTransportFactory
{
    /// <summary>The descriptions this factory's transports negotiate with.</summary>
    ISessionDescriptionFormat DescriptionFormat { get; }

    /// <summary>Makes a transport, not yet connected.</summary>
    /// <param name="signaling">The channel negotiation runs over.</param>
    /// <param name="role">Whether this side offers or answers.</param>
    /// <param name="options">The session's transport settings.</param>
    /// <returns>The transport.</returns>
    IMediaTransport Create(
        ISignalingChannel signaling,
        MediaSessionRole role,
        MediaTransportOptions options
    );
}
