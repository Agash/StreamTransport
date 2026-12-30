using System.Collections.Immutable;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// What an offer/answer exchange agreed for media and control, one immutable value the connection's parts take
/// over whole once the exchange completes.
/// </summary>
/// <param name="Remote">The peer's description.</param>
/// <param name="Media">The sections both sides accepted.</param>
/// <param name="Extensions">The header extensions both descriptions map, one map for the BUNDLE group.</param>
internal sealed record SessionAgreement(
    SdpDescription Remote,
    ImmutableArray<NegotiatedMediaInfo> Media,
    RtpExtensionMap Extensions
)
{
    /// <summary>Gets the agreement before any exchange.</summary>
    public static SessionAgreement None { get; } =
        new(new SdpDescription { Media = [] }, [], RtpExtensionMap.None);

    /// <summary>
    /// Gets a value indicating whether packets leave with Cryptex: only when the peer receives it in every
    /// section, which BUNDLE requires of it anyway (RFC 9335 section 4). Received packets carry their own
    /// marking.
    /// </summary>
    public bool SendsCryptex { get; init; }

    /// <summary>
    /// Gets a value indicating whether feedback packets go out alone (<c>rtcp-rsize</c>, RFC 5506), which every
    /// section has to list.
    /// </summary>
    public bool ReducedSizeRtcp { get; init; }

    /// <summary>Gets a value indicating whether congestion feedback is RFC 8888's.</summary>
    public bool CongestionControlFeedback { get; init; }

    /// <summary>
    /// Gets a value indicating whether congestion feedback is transport-wide: the peer offered it and not
    /// RFC 8888's, and the sequence header extension was agreed.
    /// </summary>
    public bool TransportWideFeedback { get; init; }

    /// <summary>Gets the ECN codepoint this side marks media with; not-ECT for none.</summary>
    public EcnCodepoint Ecn { get; init; }

    /// <summary>
    /// Gets the most this side may send in total, in bits per second: the peer's <c>b=CT</c>, or the sum of its
    /// limits on the sections this side sends when each has one (RFC 9429 section 5.10). Null for no limit.
    /// </summary>
    public long? SendLimitBitsPerSecond { get; init; }

    /// <summary>Gets a value indicating whether the peer sets the audio level's V bit.</summary>
    public bool PeerSignalsVoiceActivity { get; init; }

    /// <summary>Gets a value indicating whether either kind of congestion feedback flows.</summary>
    public bool HasCongestionFeedback => CongestionControlFeedback || TransportWideFeedback;

    /// <summary>The feedback both descriptions list for one of a section's codecs (RFC 4585 section 4.2).</summary>
    /// <param name="section">The section.</param>
    /// <param name="feedback">The feedback, as <c>a=rtcp-fb</c> names it.</param>
    /// <returns>Whether it was agreed.</returns>
    public static bool Agrees(NegotiatedMediaInfo section, string feedback)
    {
        for (int i = 0; i < section.Codecs.Length && i < section.RemoteCodecs.Length; i++)
        {
            if (
                section.Codecs[i].RtcpFeedback.Contains(feedback, StringComparer.OrdinalIgnoreCase)
                && section
                    .RemoteCodecs[i]
                    .RtcpFeedback.Contains(feedback, StringComparer.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a section of a kind agreed a feedback.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="feedback">The feedback.</param>
    /// <returns>Whether one did.</returns>
    public bool Agrees(SdpMediaKind kind, string feedback)
    {
        foreach (NegotiatedMediaInfo section in Media)
        {
            if (section.Kind == kind && Agrees(section, feedback))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The peer's description of an accepted section.</summary>
    /// <param name="mid">The section's identification tag.</param>
    /// <returns>The section; null when the peer has none of the tag.</returns>
    public SdpMediaDescription? RemoteSection(string mid) =>
        Remote.Media.FirstOrDefault(m => m.Mid == mid);

    /// <summary>
    /// A payload type's clock rate; video's 90 kHz for one no section lists (FlexFEC, unknown).
    /// </summary>
    /// <param name="payloadType">The payload type.</param>
    /// <param name="sent">Whether this side sends it.</param>
    /// <returns>The clock rate.</returns>
    public int ClockRateOf(byte payloadType, bool sent)
    {
        foreach (NegotiatedMediaInfo media in Media)
        {
            foreach (SdpCodec codec in sent ? media.Codecs : media.RemoteCodecs)
            {
                if (codec.PayloadType == payloadType)
                {
                    return codec.ClockRate;
                }
            }
        }

        return 90_000;
    }
}
