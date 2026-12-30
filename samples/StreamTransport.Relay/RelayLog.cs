using System.Net;

namespace StreamTransport.Relay;

/// <summary>What the relay logs.</summary>
internal static partial class RelayLog
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "StreamTransport relay listening on {Urls}"
    )]
    public static partial void Listening(ILogger logger, string urls);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "STUN server listening on UDP {Endpoint}"
    )]
    public static partial void StunListening(ILogger logger, IPEndPoint? endpoint);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "Embedded STUN disabled; expecting an external STUN/TURN (coturn)."
    )]
    public static partial void StunDisabled(ILogger logger);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Debug,
        Message = "A peer's signaling socket failed"
    )]
    public static partial void SocketFaulted(ILogger logger, Exception exception);
}
