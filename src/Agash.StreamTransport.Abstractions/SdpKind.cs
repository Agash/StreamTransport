namespace Agash.StreamTransport;

/// <summary>The kind of an SDP session description.</summary>
public enum SdpKind
{
    /// <summary>An SDP offer.</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("offer")]
    Offer,

    /// <summary>An SDP answer.</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("answer")]
    Answer,
}
