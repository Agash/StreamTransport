using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// <c>a=ecn-capable-rtp</c> (RFC 6679 section 6): in-band initiation, each side's mode, and a preference for
/// ECT(1).
/// </summary>
internal static class EcnNegotiation
{
    private const string InBand = "rtp";

    /// <summary>The attribute this side offers.</summary>
    /// <param name="support">What its sockets can do with the ECN field.</param>
    /// <returns>The attribute; null for none.</returns>
    public static SdpEcnCapability? Local(EcnSupport support) =>
        support switch
        {
            EcnSupport.None => null,
            EcnSupport.SetOnly => new SdpEcnCapability([InBand], "setonly", "1"),
            EcnSupport.ReadOnly => new SdpEcnCapability([InBand], "readonly", "1"),
            _ => new SdpEcnCapability([InBand], "setread", "1"),
        };

    /// <summary>
    /// The answer to an offer's attribute: in-band initiation when offered and when the two modes leave a
    /// direction ECN can run in (RFC 6679 section 6.1.1).
    /// </summary>
    /// <param name="offered">The offer's attribute.</param>
    /// <param name="local">This side's.</param>
    /// <returns>The attribute; null for none.</returns>
    public static SdpEcnCapability? Answer(SdpEcnCapability? offered, SdpEcnCapability? local) =>
        offered is not null
        && local is not null
        && offered.Methods.Contains(InBand, StringComparer.Ordinal)
        && ((local.CanSet && offered.CanRead) || (offered.CanSet && local.CanRead))
            ? local
            : null;

    /// <summary>
    /// The codepoint this side marks media with: only where the peer reads the field, ECT(1) when it asked for
    /// it (RFC 6679 section 7.3.1).
    /// </summary>
    /// <param name="remote">The peer's attribute.</param>
    /// <param name="local">This side's.</param>
    /// <returns>The codepoint; <see cref="EcnCodepoint.NotEct"/> for no marking.</returns>
    public static EcnCodepoint Agreed(SdpEcnCapability? remote, SdpEcnCapability? local)
    {
        if (
            remote is not { CanRead: true }
            || local is not { CanSet: true }
            || !remote.Methods.Contains(InBand, StringComparer.Ordinal)
        )
        {
            return EcnCodepoint.NotEct;
        }

        return remote.Ect == "1" ? EcnCodepoint.Ect1 : EcnCodepoint.Ect0;
    }
}
