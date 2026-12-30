using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.Stun;

/// <summary>STUN/TURN method code points (RFC 8489 / RFC 8656), encoded in 12 bits of the type field.</summary>
[SuppressMessage(
    "Design",
    "CA1028",
    Justification = "The value is the number the protocol puts on the wire, in its width."
)]
[SuppressMessage("Design", "CA1008", Justification = "STUN assigns no meaning to zero.")]
public enum StunMethod : ushort
{
    /// <summary>The STUN Binding method (RFC 8489 §3).</summary>
    Binding = 0x001,

    /// <summary>TURN Allocate (RFC 8656 section 7).</summary>
    Allocate = 0x003,

    /// <summary>TURN Refresh (RFC 8656 section 8).</summary>
    Refresh = 0x004,

    /// <summary>TURN Send indication (RFC 8656 section 11).</summary>
    Send = 0x006,

    /// <summary>TURN Data indication (RFC 8656 section 11).</summary>
    Data = 0x007,

    /// <summary>TURN CreatePermission (RFC 8656 section 10).</summary>
    CreatePermission = 0x008,

    /// <summary>TURN ChannelBind (RFC 8656 section 12).</summary>
    ChannelBind = 0x009,
}
