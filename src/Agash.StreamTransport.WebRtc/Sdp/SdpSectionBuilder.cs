using System.Collections.Immutable;
using System.Security.Cryptography;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Srtp;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// Builds this side's <c>m=</c> sections: the transport's credentials and the line's streams as they stand
/// when a description is written.
/// </summary>
/// <param name="options">The media and what this side offers.</param>
/// <param name="streams">This side's streams.</param>
/// <param name="ice">This side's ICE credentials.</param>
/// <param name="dtls">This side's certificate.</param>
/// <param name="cname">The canonical name that ties the streams together.</param>
/// <param name="ecn">What this side can do with the ECN field; null for nothing.</param>
internal sealed class SdpSectionBuilder(
    PeerConnectionOptions options,
    LocalStreams streams,
    IceSession ice,
    DtlsNegotiation dtls,
    string cname,
    SdpEcnCapability? ecn
)
{
    // The overhead JSEP takes off AS for TIAS: 50 packets a second of 40-byte headers.
    private const long HeaderBitsPerSecond = 50 * 40 * 8;

    // The msid stream every sent track belongs to: hex, since an msid is an SDP token (RFC 8866), which the
    // base64 CNAME's '/' and '=' are not.
    private readonly string _streamId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>A section this side runs.</summary>
    /// <param name="mid">Its identification tag.</param>
    /// <param name="line">The line it runs on.</param>
    /// <param name="codecs">Its codecs.</param>
    /// <param name="setup">The DTLS setup.</param>
    /// <param name="direction">Its direction.</param>
    /// <returns>The section.</returns>
    public SdpMediaDescription Build(
        string mid,
        MediaLine line,
        ImmutableArray<SdpCodec> codecs,
        SdpSetup setup,
        SdpDirection direction
    )
    {
        SdpMediaDescription section = Transport(mid, line.Kind, codecs, setup) with
        {
            Direction = direction,
            Bandwidth = ReceiveBandwidth(line, direction),
            MediaStreamId = direction.Sends ? _streamId : null,
            TrackId = direction.Sends ? $"{_streamId}-{mid}" : null,
        };
        if (line.LocalSsrc == 0)
        {
            return section;
        }

        return section with
        {
            Ssrc = streams.WireSsrc(line.LocalSsrc),
            PreviousSsrcs = streams.PreviousSsrcs(line.LocalSsrc),
            RtxSsrc =
                line.RtxSsrc is { } rtx && codecs.Any(Rtx.IsRtx) ? streams.WireSsrc(rtx) : null,
            FecSsrc =
                line.FecSsrc is { } fec && direction.Sends && codecs.Any(FlexFec.IsFlexFec)
                    ? streams.WireSsrc(fec)
                    : null,
        };
    }

    /// <summary>A section refused as offered: port 0, its protocol and formats, nothing negotiated.</summary>
    /// <param name="remote">The offered section.</param>
    /// <param name="setup">The DTLS setup.</param>
    /// <returns>The section.</returns>
    public SdpMediaDescription Refuse(SdpMediaDescription remote, SdpSetup setup) =>
        Transport(remote.Mid, remote.Kind, remote.IsRtp ? remote.Codecs : [], setup) with
        {
            Direction = SdpDirection.Inactive,
            Rejected = true,
            Extensions = [],
            Protocol = remote.Protocol,
            Formats = remote.Formats,
        };

    // The line's limit as the section writes it: TIAS as configured, AS so that JSEP's derivation from it gives
    // the same limit back (AS * 0.95 - 16000 = TIAS, RFC 9429 section 5.10).
    private static SdpBandwidth ReceiveBandwidth(MediaLine line, SdpDirection direction) =>
        direction.Receives && line.MaximumReceiveBitsPerSecond is { } limit
            ? new SdpBandwidth(
                ApplicationSpecific: (((limit + HeaderBitsPerSecond) * 100) + 94) / 95,
                TransportIndependent: limit
            )
            : default;

    private SdpMediaDescription Transport(
        string mid,
        SdpMediaKind kind,
        ImmutableArray<SdpCodec> codecs,
        SdpSetup setup
    ) =>
        new()
        {
            Kind = kind,
            Mid = mid,
            Codecs = codecs,
            IceUfrag = ice.Credentials.UsernameFragment,
            IcePwd = ice.Credentials.Password,
            IceOptions = IceOptions.Supported,
            Fingerprints = [dtls.Certificate.Fingerprint],
            Setup = setup,
            Cname = cname,
            Ecn = ecn,
            Extensions = HeaderExtensions.Offered(kind, options.EncryptHeaderExtensions),
            Cryptex = options.Cryptex,
        };
}
