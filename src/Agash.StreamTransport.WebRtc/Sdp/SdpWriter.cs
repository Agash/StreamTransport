using System.Globalization;
using System.Text;
using Agash.StreamTransport.WebRtc.Ice;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>Serializes a <see cref="SdpDescription"/> to the SDP text a WebRTC peer (including a browser) expects.</summary>
public static class SdpWriter
{
    /// <summary>Renders the session description as SDP (CRLF-terminated lines, RFC 8866).</summary>
    public static string Write(SdpDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        var sb = new StringBuilder();

        sb.Append("v=0\r\n");
        sb.Append(
            CultureInfo.InvariantCulture,
            $"o=- {description.SessionId} {description.SessionVersion} IN IP4 127.0.0.1\r\n"
        );
        sb.Append("s=-\r\n");
        sb.Append("t=0 0\r\n");
        WriteBandwidth(sb, description.Bandwidth);
        if (description.IceLite)
        {
            sb.Append("a=ice-lite\r\n");
        }

        if (description.BundleGroup is { Length: > 0 } bundled)
        {
            sb.Append("a=group:BUNDLE ").AppendJoin(' ', bundled).Append("\r\n");
        }

        sb.Append("a=msid-semantic: WMS *\r\n");

        foreach (SdpMediaDescription media in description.Media)
        {
            WriteMedia(sb, media);
        }

        return sb.ToString();
    }

    // RFC 8866 section 5.8: b= lines follow c=; AS and CT count kilobits per second, rounded up so the
    // written limit never undercuts the configured one; TIAS, RS and RR count bits (RFC 3890, RFC 3556).
    private static void WriteBandwidth(StringBuilder sb, SdpBandwidth bandwidth)
    {
        Line(sb, "CT", bandwidth.ConferenceTotal, kilobits: true);
        Line(sb, "AS", bandwidth.ApplicationSpecific, kilobits: true);
        Line(sb, "TIAS", bandwidth.TransportIndependent, kilobits: false);
        Line(sb, "RS", bandwidth.RtcpSenders, kilobits: false);
        Line(sb, "RR", bandwidth.RtcpReceivers, kilobits: false);

        static void Line(StringBuilder sb, string type, long? bits, bool kilobits)
        {
            if (bits is { } value)
            {
                sb.Append(
                    CultureInfo.InvariantCulture,
                    $"b={type}:{(kilobits ? (value + 999) / 1000 : value)}\r\n"
                );
            }
        }
    }

    private static void WriteMedia(StringBuilder sb, SdpMediaDescription media)
    {
        WriteMediaLine(sb, media);
        sb.Append("c=IN IP4 0.0.0.0\r\n");
        WriteBandwidth(sb, media.Bandwidth);
        sb.Append("a=rtcp:9 IN IP4 0.0.0.0\r\n");
        Flag(sb, media.RtcpMux, "rtcp-mux");
        Flag(sb, media.RtcpMuxOnly, "rtcp-mux-only");
        Flag(sb, media.Cryptex, "cryptex");
        Flag(sb, media.BundleOnly, "bundle-only");
        Flag(sb, media.RtcpReducedSize, "rtcp-rsize");
        sb.Append(CultureInfo.InvariantCulture, $"a=ice-ufrag:{media.IceUfrag}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"a=ice-pwd:{media.IcePwd}\r\n");
        if (media.IceOptions != IceOptions.None)
        {
            sb.Append(
                CultureInfo.InvariantCulture,
                $"a=ice-options:{IceOptionsText.Format(media.IceOptions)}\r\n"
            );
        }

        foreach (DtlsFingerprint fingerprint in media.Fingerprints)
        {
            sb.Append(CultureInfo.InvariantCulture, $"a=fingerprint:{fingerprint}\r\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"a=setup:{SetupText(media.Setup)}\r\n");
        if (media.TlsId is { } tlsId)
        {
            sb.Append(CultureInfo.InvariantCulture, $"a=tls-id:{tlsId}\r\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"a=mid:{media.Mid}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"a={DirectionText(media.Direction)}\r\n");
        if (media.MediaStreamId is { } stream && media.TrackId is { } track)
        {
            sb.Append(CultureInfo.InvariantCulture, $"a=msid:{stream} {track}\r\n");
        }

        foreach (SdpCodec codec in media.Codecs)
        {
            WriteCodec(sb, codec, media.TransportWideFeedback);
        }

        Flag(sb, media.CongestionControlFeedback, "rtcp-fb:* ack ccfb");
        Flag(sb, media.ExtmapAllowMixed, "extmap-allow-mixed");
        foreach (SdpExtension extension in media.Extensions)
        {
            WriteExtension(sb, extension);
        }

        if (media.Ecn is { } ecn && !ecn.Methods.IsEmpty)
        {
            WriteEcn(sb, ecn);
        }

        foreach (IceCandidate candidate in media.Candidates)
        {
            sb.Append(CultureInfo.InvariantCulture, $"a={candidate.ToSdp()}\r\n");
        }

        Flag(sb, media.EndOfCandidates, "end-of-candidates");
        if (media.Ssrc is { } ssrc)
        {
            WriteSources(sb, media, ssrc);
        }
    }

    private static void Flag(StringBuilder sb, bool stated, string attribute)
    {
        if (stated)
        {
            sb.Append("a=").Append(attribute).Append("\r\n");
        }
    }

    private static void WriteMediaLine(StringBuilder sb, SdpMediaDescription media)
    {
        string kind = media.Kind switch
        {
            SdpMediaKind.Audio => "audio",
            SdpMediaKind.Video => "video",
            _ => "application",
        };

        sb.Append(
            CultureInfo.InvariantCulture,
            $"m={kind} {(media.Rejected || media.BundleOnly ? 0 : 9)} {media.Protocol}"
        );
        foreach (SdpCodec codec in media.Codecs)
        {
            sb.Append(CultureInfo.InvariantCulture, $" {codec.PayloadType}");
        }

        if (media.Codecs.Length == 0)
        {
            foreach (string format in media.Formats)
            {
                sb.Append(' ').Append(format);
            }
        }

        // RFC 8866 section 5.14: an m= line lists at least one format, a rejected one with nothing to list too.
        if (media.Codecs.Length == 0 && media.Formats.Length == 0)
        {
            sb.Append(" 0");
        }

        sb.Append("\r\n");
    }

    private static void WriteCodec(StringBuilder sb, SdpCodec codec, bool transportWideFeedback)
    {
        sb.Append(
            CultureInfo.InvariantCulture,
            $"a=rtpmap:{codec.PayloadType} {codec.EncodingName}/{codec.ClockRate}"
        );
        if (codec.Channels is { } channels)
        {
            sb.Append(CultureInfo.InvariantCulture, $"/{channels}");
        }

        sb.Append("\r\n");
        foreach (string feedback in codec.RtcpFeedback)
        {
            sb.Append(
                CultureInfo.InvariantCulture,
                $"a=rtcp-fb:{codec.PayloadType} {feedback}\r\n"
            );
        }

        if (transportWideFeedback)
        {
            sb.Append(
                CultureInfo.InvariantCulture,
                $"a=rtcp-fb:{codec.PayloadType} transport-cc\r\n"
            );
        }

        if (!string.IsNullOrEmpty(codec.FormatParameters))
        {
            sb.Append(
                CultureInfo.InvariantCulture,
                $"a=fmtp:{codec.PayloadType} {codec.FormatParameters}\r\n"
            );
        }
    }

    private static void WriteExtension(StringBuilder sb, SdpExtension extension)
    {
        sb.Append(CultureInfo.InvariantCulture, $"a=extmap:{extension.Id}");
        if (extension.Direction is { } direction)
        {
            sb.Append('/').Append(DirectionText(direction));
        }

        sb.Append(' ').Append(extension.Uri);
        if (extension.Attributes is { Length: > 0 } attributes)
        {
            sb.Append(' ').Append(attributes);
        }

        sb.Append("\r\n");
    }

    private static void WriteEcn(StringBuilder sb, SdpEcnCapability ecn)
    {
        sb.Append("a=ecn-capable-rtp: ").AppendJoin(',', ecn.Methods);
        List<string> parameters = [];
        if (ecn.Mode is { } mode)
        {
            parameters.Add($"mode={mode}");
        }

        if (ecn.Ect is { } ect)
        {
            parameters.Add($"ect={ect}");
        }

        if (parameters.Count > 0)
        {
            sb.Append(' ').AppendJoin("; ", parameters);
        }

        sb.Append("\r\n");
    }

    private static void WriteSources(StringBuilder sb, SdpMediaDescription media, uint ssrc)
    {
        string cname = media.Cname ?? "streamtransport";
        if (media.RtxSsrc is { } rtx)
        {
            sb.Append(CultureInfo.InvariantCulture, $"a=ssrc-group:FID {ssrc} {rtx}\r\n");
        }

        if (media.FecSsrc is { } fec)
        {
            sb.Append(CultureInfo.InvariantCulture, $"a=ssrc-group:FEC-FR {ssrc} {fec}\r\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"a=ssrc:{ssrc} cname:{cname}\r\n");
        if (media.PreviousSsrcs.Length > 0)
        {
            sb.Append(
                CultureInfo.InvariantCulture,
                $"a=ssrc:{ssrc} previous-ssrc:{string.Join(' ', media.PreviousSsrcs)}\r\n"
            );
        }

        if (media.RtxSsrc is { } rtxSsrc)
        {
            sb.Append(CultureInfo.InvariantCulture, $"a=ssrc:{rtxSsrc} cname:{cname}\r\n");
        }

        if (media.FecSsrc is { } fecSsrc)
        {
            sb.Append(CultureInfo.InvariantCulture, $"a=ssrc:{fecSsrc} cname:{cname}\r\n");
        }
    }

    private static string SetupText(SdpSetup setup) =>
        setup switch
        {
            SdpSetup.Active => "active",
            SdpSetup.Passive => "passive",
            _ => "actpass",
        };

    private static string DirectionText(SdpDirection direction) =>
        direction switch
        {
            SdpDirection.SendOnly => "sendonly",
            SdpDirection.RecvOnly => "recvonly",
            SdpDirection.Inactive => "inactive",
            _ => "sendrecv",
        };
}
