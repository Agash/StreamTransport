namespace Agash.StreamTransport.WebRtc.Srtp;

/// <summary>What a description means for the DTLS association (RFC 8842 section 3.1).</summary>
internal enum DtlsAssociationChange
{
    /// <summary>The first association, or the one that stands.</summary>
    None,

    /// <summary>A new association replaces the one that stands.</summary>
    Replaced,

    /// <summary>A new association was asked for and is not made.</summary>
    Refused,
}
