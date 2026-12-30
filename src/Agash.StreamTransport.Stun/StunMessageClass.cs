namespace Agash.StreamTransport.Stun;

/// <summary>The class of a STUN message (RFC 8489 §5), encoded in two non-contiguous bits of the type field.</summary>
public enum StunMessageClass
{
    /// <summary>A request, which elicits a response.</summary>
    Request = 0b00,

    /// <summary>An indication, which elicits no response.</summary>
    Indication = 0b01,

    /// <summary>A success response to a request.</summary>
    SuccessResponse = 0b10,

    /// <summary>An error response to a request.</summary>
    ErrorResponse = 0b11,
}
