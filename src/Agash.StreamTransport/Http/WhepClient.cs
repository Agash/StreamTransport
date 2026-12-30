using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Http;

/// <summary>Plays media from a WHEP endpoint, as a streaming service hosts one.</summary>
public static class WhepClient
{
    /// <summary>Plays a WHEP endpoint into the sinks of <paramref name="endpoints"/>.</summary>
    /// <param name="sessions">Makes the media session.</param>
    /// <param name="endpoint">The WHEP endpoint URL.</param>
    /// <param name="endpoints">Where the received video and audio go.</param>
    /// <param name="options">How the session is set up.</param>
    /// <param name="signaling">How the server is reached; defaults when null.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="cancellationToken">Cancels playing.</param>
    /// <returns>The session, answered; it connects in the background.</returns>
    /// <exception cref="HttpRequestException">The server refused the offer.</exception>
    public static Task<HttpMediaSession> PlayAsync(
        IMediaSessionFactory sessions,
        Uri endpoint,
        MediaEndpoints endpoints,
        MediaSessionOptions options,
        HttpSignalingOptions? signaling = null,
        ILogger? logger = null,
        CancellationToken cancellationToken = default
    ) =>
        HttpMediaSession.StartAsync(
            sessions,
            endpoint,
            endpoints,
            options,
            signaling,
            logger ?? NullLogger.Instance,
            cancellationToken
        );
}
