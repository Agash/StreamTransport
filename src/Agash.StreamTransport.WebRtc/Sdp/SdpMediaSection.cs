using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>The lines of one media description.</summary>
internal sealed class SdpMediaSection : SdpSection
{
    private static readonly SearchValues<char> _tokenChars = SearchValues.Create(
        "!#$%&'*+-.0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ^_`abcdefghijklmnopqrstuvwxyz{|}~"
    );

    private readonly SdpPayloadTypes _payloadTypes;

    private SdpMediaSection(ImmutableArray<int> payloadTypes) =>
        _payloadTypes = new SdpPayloadTypes(payloadTypes);

    public SdpMediaKind Kind { get; private init; }

    /// <summary>Gets a value indicating whether the port is 0: rejected, or bundle-only.</summary>
    public bool PortZero { get; private init; }

    public string Protocol { get; private init; } = "";

    public ImmutableArray<string> Formats { get; private init; } = [];

    public string? Mid { get; private set; }

    public string? MediaStreamId { get; private set; }

    public string? TrackId { get; private set; }

    public string? TlsId { get; private set; }

    public bool InvalidTlsId { get; private set; }

    public bool RtcpMux { get; private set; }

    public bool RtcpMuxOnly { get; private set; }

    public bool RtcpReducedSize { get; private set; }

    public bool BundleOnly { get; private set; }

    public bool CongestionControlFeedback => _payloadTypes.CongestionControlFeedback;

    public bool TransportWideFeedback => _payloadTypes.TransportWideFeedback;

    public SdpEcnCapability? Ecn { get; private set; }

    public uint? Ssrc { get; private set; }

    public string? Cname { get; private set; }

    public uint? RtxSsrc { get; private set; }

    public uint? FecSsrc { get; private set; }

    public ImmutableArray<uint>.Builder PreviousSsrcs { get; } =
        ImmutableArray.CreateBuilder<uint>();

    protected override bool IsSession => false;

    /// <summary>Starts a media description at its <c>m=</c> line.</summary>
    /// <param name="line">The line's value: kind, port, protocol and formats.</param>
    /// <returns>The description; null when the line lacks one of the first three.</returns>
    public static SdpMediaSection? Start(string line)
    {
        string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return null;
        }

        ImmutableArray<int>.Builder payloadTypes = ImmutableArray.CreateBuilder<int>(parts.Length);
        foreach (string format in parts.AsSpan(3))
        {
            if (int.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out int type))
            {
                payloadTypes.Add(type);
            }
        }

        return new SdpMediaSection(payloadTypes.DrainToImmutable())
        {
            Kind = parts[0] switch
            {
                "audio" => SdpMediaKind.Audio,
                "video" => SdpMediaKind.Video,
                _ => SdpMediaKind.Application,
            },
            PortZero = parts[1] == "0",
            Protocol = parts[2],
            Formats = ImmutableCollectionsMarshal.AsImmutableArray(parts[3..]),
        };
    }

    /// <inheritdoc/>
    public override void Apply(string name, string value)
    {
        switch (name)
        {
            case "mid":
                Mid = value;
                break;
            case "msid":
                ReadStream(value);
                break;
            case "tls-id":
                TlsId = SdpAttributes.IsTlsId(value) ? value : null;
                InvalidTlsId |= TlsId is null;
                break;
            case "rtcp-mux":
                RtcpMux = true;
                break;
            case "rtcp-mux-only":
                RtcpMuxOnly = true;
                break;
            case "rtcp-rsize":
                RtcpReducedSize = true;
                break;
            case "bundle-only":
                BundleOnly = true;
                break;
            case "rtpmap":
                _payloadTypes.ReadMapping(value);
                break;
            case "fmtp":
                _payloadTypes.ReadParameters(value);
                break;
            case "rtcp-fb":
                _payloadTypes.ReadFeedback(value);
                break;
            case "ecn-capable-rtp":
                Ecn = SdpAttributes.ParseEcn(value);
                break;
            case "ssrc":
                ReadSource(value);
                break;
            case "ssrc-group":
                ReadGroup(value);
                break;
            default:
                base.Apply(name, value);
                break;
        }
    }

    /// <summary>
    /// The description these lines make, with what the session and the tagged section of its BUNDLE group say
    /// for it.
    /// </summary>
    /// <param name="session">The session's lines.</param>
    /// <param name="bundle">The tagged section, when this one is bundled with another.</param>
    /// <param name="index">Which media description it is, its name when it has none.</param>
    /// <returns>The description; null when it cannot be negotiated.</returns>
    public SdpMediaDescription? Build(SdpSessionSection session, SdpMediaSection? bundle, int index)
    {
        SdpTransportLines transport = new(this, bundle, session);
        ImmutableArray<DtlsFingerprint> fingerprints = transport.Fingerprints;
        SdpSetup? setup = transport.Setup;

        // RFC 9143 section 6: port 0 with bundle-only is a bundled section, not a rejected one.
        bool rejected = PortZero && !BundleOnly;

        // JSEP: no usable fingerprint is a negotiation failure. RFC 8842 section 5.1: DTLS never uses
        // holdconn, and a setup value outside RFC 4145's is not SDP this reader can act on. RFC 8842
        // section 4: a tls-id outside its syntax is malformed. A rejected section negotiates nothing,
        // so it needs neither.
        if (InvalidTlsId || (!rejected && (fingerprints.IsEmpty || setup is null)))
        {
            return null;
        }

        return new SdpMediaDescription
        {
            Kind = Kind,
            Mid = Mid ?? index.ToString(CultureInfo.InvariantCulture),
            Direction = Direction ?? session.Direction ?? SdpDirection.SendRecv,
            Rejected = rejected,
            BundleOnly = BundleOnly,
            Protocol = Protocol,
            Formats = Formats,
            RtcpMuxOnly = transport.RtcpMuxOnly,
            Cryptex = Cryptex || session.Cryptex,
            Codecs = _payloadTypes.ToCodecs(),
            IceUfrag = transport.IceUfrag,
            IcePwd = transport.IcePwd,
            Fingerprints = fingerprints,
            TlsId = transport.TlsId,
            Setup = setup ?? SdpSetup.ActPass,
            RtcpMux = transport.RtcpMux,
            RtcpReducedSize = transport.RtcpReducedSize,
            CongestionControlFeedback = CongestionControlFeedback,
            TransportWideFeedback = TransportWideFeedback,
            Ecn = Ecn,
            // RFC 8285 section 5: mappings are all at session level or all at media level.
            Extensions = (Extensions.Count > 0 ? Extensions : session.Extensions).ToImmutable(),
            ExtmapAllowMixed = ExtmapAllowMixed || session.ExtmapAllowMixed,
            Ssrc = Ssrc,
            RtxSsrc = RtxSsrc,
            FecSsrc = FecSsrc,
            PreviousSsrcs = PreviousSsrcs.ToImmutable(),
            MediaStreamId = MediaStreamId,
            TrackId = TrackId,
            Cname = Cname,
            Candidates = [.. session.Candidates, .. Candidates],
            IgnoredCandidates = [.. session.IgnoredCandidates, .. IgnoredCandidates],
            IceOptions = transport.IceOptions,
            EndOfCandidates = EndOfCandidates || session.EndOfCandidates,
            Bandwidth = Bandwidth,
        };
    }

    // RFC 8830 section 2 and RFC 8866 section 9: 1*64 token-char.
    private static bool IsMsidId(string id) =>
        id.Length is > 0 and <= 64 && !id.AsSpan().ContainsAnyExcept(_tokenChars);

    private static bool TryParse(string text, out uint value) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    // RFC 8830 section 2: msid-id [SP msid-appdata], each 1*64 token-char; an id that is not leaves the
    // section without one.
    private void ReadStream(string value)
    {
        int space = value.IndexOf(' ', StringComparison.Ordinal);
        string stream = space < 0 ? value : value[..space];
        string? track = space < 0 ? null : value[(space + 1)..].Trim();
        if (IsMsidId(stream) && (track is null || IsMsidId(track)))
        {
            MediaStreamId = stream;
            TrackId = track;
        }
    }

    private void ReadGroup(string value)
    {
        if (SdpAttributes.TryAfter(value, "FID ", out string retransmission))
        {
            ReadRetransmissionGroup(retransmission);
        }
        else if (SdpAttributes.TryAfter(value, "FEC-FR ", out string repair))
        {
            ReadRepairGroup(repair);
        }
    }

    // a=ssrc lines name the media SSRC first; a later one (the RTX SSRC, a FEC SSRC) does not
    // replace it. An FID group says which is which.
    private void ReadSource(string value)
    {
        string[] parts = value.Split(' ', 2);
        if (TryParse(parts[0], out uint ssrc))
        {
            Ssrc ??= ssrc;
            if (parts.Length == 2 && SdpAttributes.TryAfter(parts[1], "cname:", out string cname))
            {
                Cname ??= cname;
            }
            else if (
                parts.Length == 2
                && SdpAttributes.TryAfter(parts[1], "previous-ssrc:", out string previous)
                && ssrc == Ssrc
            )
            {
                // RFC 5576 section 6.2: one or more SSRCs the source used before.
                foreach (string each in previous.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (TryParse(each, out uint old))
                    {
                        PreviousSsrcs.Add(old);
                    }
                }
            }
        }
    }

    // a=ssrc-group:FEC-FR <media> <fec> (RFC 5956, RFC 8627).
    private void ReadRepairGroup(string value)
    {
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (
            parts.Length == 2
            && TryParse(parts[0], out uint media)
            && TryParse(parts[1], out uint fec)
        )
        {
            Ssrc = media;
            FecSsrc = fec;
        }
    }

    // a=ssrc-group:FID <media> <rtx> (RFC 5576, RFC 4588).
    private void ReadRetransmissionGroup(string value)
    {
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (
            parts.Length == 2
            && TryParse(parts[0], out uint media)
            && TryParse(parts[1], out uint rtx)
        )
        {
            Ssrc = media;
            RtxSsrc = rtx;
        }
    }
}
