using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Http;

/// <summary>Publishes media to a WHIP endpoint (RFC 9725), as OBS or a streaming service hosts one.</summary>
public static class WhipClient
{
    /// <summary>Publishes the sources of <paramref name="endpoints"/> to a WHIP endpoint.</summary>
    /// <param name="sessions">Makes the media session.</param>
    /// <param name="endpoint">The WHIP endpoint URL.</param>
    /// <param name="endpoints">The video and audio to send.</param>
    /// <param name="options">How the session is set up.</param>
    /// <param name="signaling">How the server is reached; defaults when null.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="cancellationToken">Cancels publishing.</param>
    /// <returns>The session, answered; it connects in the background.</returns>
    /// <exception cref="HttpRequestException">The server refused the offer.</exception>
    public static Task<HttpMediaSession> PublishAsync(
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
