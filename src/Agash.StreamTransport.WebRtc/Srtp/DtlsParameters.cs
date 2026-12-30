using System.Collections.Immutable;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Srtp;

/// <summary>What a DTLS association's handshake runs with.</summary>
/// <param name="Role">This side's role.</param>
/// <param name="Certificate">The certificate this side authenticates with.</param>
/// <param name="RemoteFingerprints">The fingerprints the peer signalled, one of which its certificate has.</param>
internal sealed record DtlsParameters(
    DtlsRole Role,
    RtcCertificate Certificate,
    ImmutableArray<DtlsFingerprint> RemoteFingerprints
);
