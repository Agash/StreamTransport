namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>An <c>a=ecn-capable-rtp:</c> attribute (RFC 6679 section 6.1).</summary>
/// <param name="Methods">The ECN initiation methods (<c>rtp</c>, <c>ice</c>, <c>leap</c>), most preferred first.</param>
/// <param name="Mode">
/// <c>setread</c>, <c>setonly</c> or <see langword="readonly"/>: what the endpoint can do with the ECN field;
/// <c>setread</c> when absent.
/// </param>
/// <param name="Ect">The ECT codepoint the endpoint prefers to receive: <c>0</c>, <c>1</c> or <c>random</c>; 0 when absent.</param>
public sealed record SdpEcnCapability(
    System.Collections.Immutable.ImmutableArray<string> Methods,
    string? Mode,
    string? Ect
)
{
    /// <summary>Gets a value indicating whether the endpoint can mark the datagrams it sends.</summary>
    public bool CanSet => Mode is null or "setread" or "setonly";

    /// <summary>Gets a value indicating whether the endpoint can read the marks of the datagrams it receives.</summary>
    public bool CanRead => Mode is null or "setread" or "readonly";
}
