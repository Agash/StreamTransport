using System.Buffers.Text;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Agash.StreamTransport.WebRtc.Sdp;
using Dtls.Core;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Srtp;

/// <summary>
/// Which DTLS association the descriptions agree on (RFC 8842): this side's role, certificate and tls-id, and
/// what identifies the association that stands. A description asking for another (another tls-id, fingerprint
/// set or role) is taken with an ICE restart, which gives the association its own 5-tuple (sections 5.1 and
/// 6), and refused without one (section 5.3).
/// </summary>
/// <param name="certificate">The certificate this side authenticates with.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class DtlsNegotiation(RtcCertificate certificate, ILogger logger)
{
    private Association? _agreed;

    // This side offered a new association (section 5.5), and the certificate it had before, which stays if the
    // peer keeps the association it has.
    private bool _renewing;
    private RtcCertificate? _renewedFrom;

    /// <summary>Gets the certificate this side authenticates with; a renewal can bring another.</summary>
    public RtcCertificate Certificate { get; private set; } = certificate;

    /// <summary>
    /// Gets this side's tls-id (section 4): 144 random bits, in the attribute's alphabet. A new one names each
    /// new association.
    /// </summary>
    public string LocalTlsId { get; private set; } = NewTlsId();

    /// <summary>Gets a value indicating whether the last offer asked for an association this side does not make.</summary>
    public bool RefusesOffer { get; private set; }

    /// <summary>Gets a value indicating whether an exchange has agreed on an association.</summary>
    public bool IsAgreed => _agreed is not null;

    /// <summary>
    /// The role this side answers with: the one an active or passive offer leaves, or for actpass the one
    /// already agreed, the client's at first (RFC 5763 section 5, RFC 8842 section 5.3).
    /// </summary>
    /// <param name="offered">The offer's setup.</param>
    /// <returns>This side's role.</returns>
    public DtlsRole RoleFor(SdpSetup offered) =>
        offered switch
        {
            SdpSetup.Active => DtlsRole.Server,
            SdpSetup.Passive => DtlsRole.Client,
            _ => _agreed?.Role ?? DtlsRole.Client,
        };

    /// <summary>Takes what a remote description says about the association.</summary>
    /// <param name="remote">The section that carries the transport.</param>
    /// <param name="type">Offer or answer.</param>
    /// <param name="restart">Whether it is an offer that restarts ICE.</param>
    /// <returns>What it means for the association that stands.</returns>
    public DtlsAssociationChange Apply(SdpMediaDescription remote, SdpType type, bool restart)
    {
        DtlsRole role = RemoteRole(remote.Setup, type);
        RefusesOffer = false;
        if (_agreed is { } standing && standing.AskedToChange(remote, role))
        {
            if (!(type == SdpType.Offer ? restart : _renewing))
            {
                LogRefused(logger, type);
                RefusesOffer = type == SdpType.Offer;
                return DtlsAssociationChange.Refused;
            }

            _agreed = new Association(remote.TlsId, remote.Fingerprints, role);
            if (type == SdpType.Offer)
            {
                // Section 5.2: an answer that agrees to a new association carries a new tls-id.
                LocalTlsId = NewTlsId();
            }

            _renewing = false;
            _renewedFrom = null;
            LogReplaced(logger, type, role);
            return DtlsAssociationChange.Replaced;
        }

        if (type == SdpType.Answer)
        {
            KeepAssociation();
            _ = Agree(remote, role);
        }

        return DtlsAssociationChange.None;
    }

    /// <summary>Agrees to an offer's association, when none stands yet, by answering it.</summary>
    /// <param name="offered">The section that carries the transport.</param>
    /// <returns>This side's role.</returns>
    public DtlsRole Answer(SdpMediaDescription offered) => Agree(offered, RoleFor(offered.Setup));

    /// <summary>What the agreed association's handshake runs with.</summary>
    /// <returns>The parameters.</returns>
    public DtlsParameters Parameters()
    {
        Association agreed = _agreed
            ?? throw new InvalidOperationException("No exchange has agreed on a DTLS association.");
        return new DtlsParameters(agreed.Role, Certificate, agreed.RemoteFingerprints);
    }

    /// <summary>Asks for a new association with the next offer (section 5.5).</summary>
    /// <param name="certificate">The certificate for it; the current one when null.</param>
    public void Renew(RtcCertificate? certificate)
    {
        if (!IsAgreed)
        {
            throw new InvalidOperationException(
                "There is no DTLS association to renew until the first exchange completes."
            );
        }

        _renewing = true;
        LocalTlsId = NewTlsId();
        if (certificate is not null)
        {
            _renewedFrom ??= Certificate;
            Certificate = certificate;
        }

        LogOffered(logger);
    }

    private static string NewTlsId() =>
        Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(18));

    [LoggerMessage(
        EventId = 1106,
        Level = LogLevel.Information,
        Message = "Offering a new DTLS association with an ICE restart (RFC 8842 section 5.5)"
    )]
    private static partial void LogOffered(ILogger logger);

    [LoggerMessage(
        EventId = 1107,
        Level = LogLevel.Information,
        Message = "The {Type} asks for a new DTLS association as {Role}; it is made on the restarted ICE session"
    )]
    private static partial void LogReplaced(ILogger logger, SdpType type, DtlsRole role);

    [LoggerMessage(
        EventId = 1108,
        Level = LogLevel.Information,
        Message = "The peer kept the DTLS association this side offered to replace (RFC 8842 section 5.5)"
    )]
    private static partial void LogKept(ILogger logger);

    [LoggerMessage(
        EventId = 1188,
        Level = LogLevel.Warning,
        Message = "The remote {Type} asks for a new DTLS association (RFC 8842 section 3.1); this connection keeps its own and refuses it"
    )]
    private static partial void LogRefused(ILogger logger, SdpType type);

    // The answerer's choice decides the offerer's role: their active leaves this side the server.
    private DtlsRole RemoteRole(SdpSetup setup, SdpType type)
    {
        if (type == SdpType.Offer)
        {
            return RoleFor(setup);
        }

        return setup == SdpSetup.Active ? DtlsRole.Server : DtlsRole.Client;
    }

    private DtlsRole Agree(SdpMediaDescription remote, DtlsRole role)
    {
        _agreed ??= new Association(remote.TlsId, remote.Fingerprints, role);
        return role;
    }

    // Section 5.5: the peer kept the association this side offered to replace.
    private void KeepAssociation()
    {
        if (!_renewing)
        {
            return;
        }

        _renewing = false;
        if (_renewedFrom is { } previous)
        {
            Certificate = previous;
            _renewedFrom = null;
        }

        LogKept(logger);
    }

    // What identifies an association (section 3.1).
    private sealed record Association(
        string? RemoteTlsId,
        ImmutableArray<DtlsFingerprint> RemoteFingerprints,
        DtlsRole Role
    )
    {
        public bool AskedToChange(SdpMediaDescription remote, DtlsRole role) =>
            role != Role
            || (RemoteTlsId is not null && remote.TlsId is not null && remote.TlsId != RemoteTlsId)
            || !RemoteFingerprints.ToHashSet().SetEquals(remote.Fingerprints);
    }
}
