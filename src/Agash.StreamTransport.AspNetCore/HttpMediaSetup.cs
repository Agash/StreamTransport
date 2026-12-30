namespace Agash.StreamTransport.AspNetCore;

/// <summary>What a session made for an HTTP offer sends and receives, and how it is set up.</summary>
/// <param name="Endpoints">
/// For WHIP ingest, the sinks the publisher's media goes to; for WHEP playback, the sources the player
/// receives.
/// </param>
/// <param name="Options">How the session is set up.</param>
public sealed record HttpMediaSetup(MediaEndpoints Endpoints, MediaSessionOptions Options)
{
    /// <summary>Gets or initializes called once with the session made for the offer, before it starts.</summary>
    public Action<IMediaSession>? Started { get; init; }

    /// <summary>Gets or initializes called once when the session ends, by the client's DELETE, a failure or shutdown.</summary>
    public Func<ValueTask>? Ended { get; init; }
}
