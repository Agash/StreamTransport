using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// Makes media sessions. A session runs over the registered <see cref="IMediaTransportFactory"/>'s
/// transport, so rooms, publishers and subscribers work over any transport unchanged.
/// </summary>
public interface IMediaSessionFactory
{
    /// <summary>The descriptions the sessions' transport negotiates with.</summary>
    ISessionDescriptionFormat DescriptionFormat { get; }

    /// <summary>Makes a session with one peer.</summary>
    /// <param name="signaling">The channel negotiation runs over.</param>
    /// <param name="role">Whether this side offers or answers.</param>
    /// <param name="endpoints">What is sent and where what is received goes.</param>
    /// <param name="options">How the session is set up.</param>
    /// <returns>The session, not yet started.</returns>
    IMediaSession Create(
        ISignalingChannel signaling,
        MediaSessionRole role,
        MediaEndpoints endpoints,
        MediaSessionOptions options
    );
}
