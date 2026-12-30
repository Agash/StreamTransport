namespace Agash.StreamTransport.Stun;

/// <summary>The password algorithms a long-term key comes from (RFC 8489 section 18.5).</summary>
public enum StunPasswordAlgorithm : ushort
{
    /// <summary>MD5, for servers that list no algorithms (section 18.5.1.1).</summary>
    Md5 = 0x0001,

    /// <summary>SHA-256 (section 18.5.1.2).</summary>
    Sha256 = 0x0002,
}
