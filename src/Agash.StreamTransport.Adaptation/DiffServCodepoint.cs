using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.Adaptation;

/// <summary>The Differentiated Services codepoints WebRTC uses (RFC 8837 section 5, after RFC 4594).</summary>
[SuppressMessage(
    "Design",
    "CA1028",
    Justification = "The value is the number the protocol puts on the wire, in its width."
)]
public enum DiffServCodepoint : byte
{
    /// <summary>Default forwarding, best effort (RFC 2474).</summary>
    Default = 0,

    /// <summary>Lower effort, less than best effort (RFC 8622).</summary>
    LowerEffort = 1,

    /// <summary>Assured forwarding class 1, low drop precedence: high-priority data.</summary>
    Af11 = 10,

    /// <summary>Assured forwarding class 2, low drop precedence: high-priority data.</summary>
    Af21 = 18,

    /// <summary>Assured forwarding class 4, low drop precedence: high-priority interactive video.</summary>
    Af41 = 34,

    /// <summary>Assured forwarding class 4, medium drop precedence.</summary>
    Af42 = 36,

    /// <summary>Assured forwarding class 4, high drop precedence: dropped first within the class.</summary>
    Af43 = 38,

    /// <summary>Expedited forwarding (RFC 3246): audio.</summary>
    Expedited = 46,
}
