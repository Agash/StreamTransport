using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Http;

/// <summary>
/// A session signaled over HTTP: WHIP to publish (RFC 9725), WHEP to play. The client posts its offer,
/// with every candidate in it, and the server answers once. Candidates gathered later, such as on an
/// interface that came up mid-session, go to the resource in <c>PATCH</c> requests (RFC 9725 section 4.3.2),
/// so a server behind a firewall checks the new address and lets it in. Disposing the session deletes the
/// resource the server made for it.
/// </summary>
public sealed class HttpMediaSession : IAsyncDisposable
{
    private readonly HttpSdpChannel _channel;

    internal HttpMediaSession(IMediaSession session, HttpSdpChannel channel)
    {
        Session = session;
        _channel = channel;
    }

    /// <summary>Gets the media session.</summary>
    public IMediaSession Session { get; }

    /// <summary>Gets the server's resource for this session, once it answered.</summary>
    public Uri? Resource => _channel.Resource;

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync().ConfigureAwait(false);
        await _channel.DisposeAsync().ConfigureAwait(false);
    }

    // Starts a session as the offerer over a channel that posts its offer to the endpoint.
    internal static async Task<HttpMediaSession> StartAsync(
        IMediaSessionFactory sessions,
        Uri endpoint,
        MediaEndpoints endpoints,
        MediaSessionOptions options,
        HttpSignalingOptions? signaling,
        ILogger logger,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);
        signaling ??= new HttpSignalingOptions();
        HttpSdpChannel.RequireSecure(endpoint, signaling);
        HttpSdpChannel channel = new(endpoint, signaling, sessions.DescriptionFormat, logger);
        IMediaSession? session = null;
        try
        {
            if (options.Transport.IceServers.IsEmpty)
            {
                // The server's own STUN and TURN servers, when it advertises them.
                options = options with
                {
                    Transport = options.Transport with
                    {
                        IceServers =
                        [
                            .. await channel
                                .DiscoverIceServersAsync(cancellationToken)
                                .ConfigureAwait(false),
                        ],
                    },
                };
            }

            session = sessions.Create(channel, MediaSessionRole.Offerer, endpoints, options);
            await session.StartAsync(cancellationToken).ConfigureAwait(false);
            await channel.Answered.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new HttpMediaSession(session, channel);
        }
        catch
        {
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }

            await channel.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
