using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>The FlexFEC an exchange agreed, each way.</summary>
/// <param name="Send">How this side protects its media; null for not.</param>
/// <param name="Receive">How the peer protects its; null for not.</param>
internal sealed record FecConfiguration(FecSender? Send, FecReceiver? Receive)
{
    /// <summary>
    /// This side protects its media on its FEC SSRC when both sides list the flexfec codec and it announced an FEC
    /// SSRC; it recovers the peer's media from the repairs on the SSRC the peer's FEC-FR group names. RFC 8627
    /// section 1.1.7 has an answer to an offer of both FlexFEC and RTX keep only FlexFEC; this side keeps both, as
    /// libwebrtc does, using FEC parity next to RFC 4588 retransmission.
    /// </summary>
    /// <param name="agreement">The agreement.</param>
    /// <param name="streams">This side's streams.</param>
    /// <returns>The configuration.</returns>
    public static FecConfiguration From(SessionAgreement agreement, LocalStreams streams)
    {
        FecSender? send = null;
        FecReceiver? receive = null;
        foreach (NegotiatedMediaInfo media in agreement.Media)
        {
            if (
                media.Codecs.FirstOrDefault(FlexFec.IsFlexFec) is not { EncodingName: not null } fec
            )
            {
                continue;
            }

            SdpMediaDescription? theirs = agreement.RemoteSection(media.Mid);
            if (
                media.LocalSsrc != 0
                && streams.LineFor(media.Mid, media.Kind)?.FecSsrc is { } local
            )
            {
                SdpCodec agreed = theirs?.Codecs.FirstOrDefault(FlexFec.IsFlexFec) ?? default;
                send = new FecSender(
                    media.LocalSsrc,
                    local,
                    (byte)fec.PayloadType,
                    FlexFec.RepairWindow(agreed.EncodingName is null ? fec : agreed)
                );
            }

            if (theirs is { Ssrc: { } remoteMedia, FecSsrc: { } remoteFec })
            {
                receive = new FecReceiver(remoteMedia, remoteFec);
            }
        }

        return new FecConfiguration(send, receive);
    }
}
