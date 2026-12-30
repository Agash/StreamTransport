namespace Agash.StreamTransport.WebRtc;

/// <summary>What FlexFEC a negotiation agreed, each way.</summary>
/// <param name="Send">How this endpoint protects its media, or null when it sends no repairs.</param>
/// <param name="Receive">Whose media the peer's repairs protect, or null when it sends none.</param>
internal sealed record FecConfiguration(FecSender? Send, FecReceiver? Receive)
{
    public static FecConfiguration None { get; } = new(Send: null, Receive: null);
}
