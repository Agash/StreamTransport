using System.Collections.Immutable;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Srtp;
using Dtls.Core;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// Writes this side's offers and answers (RFC 9429 sections 5.2 and 5.3, RFC 3264) and works out what an
/// exchange agreed. All media runs on one BUNDLE transport with RTCP multiplexed.
/// </summary>
/// <param name="options">What this side offers.</param>
/// <param name="streams">This side's streams.</param>
/// <param name="dtls">The DTLS association the descriptions agree on.</param>
/// <param name="sections">Builds this side's sections.</param>
/// <param name="ecn">What this side can do with the ECN field; null for nothing.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class SessionNegotiator(
    PeerConnectionOptions options,
    LocalStreams streams,
    DtlsNegotiation dtls,
    SdpSectionBuilder sections,
    SdpEcnCapability? ecn,
    ILogger logger
)
{
    // RFC 3264 section 8: one o= session id for the connection, the version one higher per description.
    private readonly long _sessionId = SecureRandom.SessionId();
    private long _sessionVersion;

    // This side's last description: a later offer goes on from it, whichever side offered.
    private SdpDescription? _local;
    private SessionAgreement _agreed = SessionAgreement.None;

    /// <summary>
    /// An offer: the configured lines at first, and from then on the session as it stands with the current
    /// credentials.
    /// </summary>
    /// <returns>The offer.</returns>
    public SdpDescription Offer()
    {
        _local = _local is { } standing ? Reoffer(standing) : FirstOffer();
        return _local;
    }

    /// <summary>The answer to an offer, and what it agrees.</summary>
    /// <param name="offer">The offer.</param>
    /// <returns>The answer and the agreement.</returns>
    public (SdpDescription Answer, SessionAgreement Agreement) Answer(SdpDescription offer)
    {
        SdpMediaDescription transport = offer.TransportSection;
        SdpSetup setup =
            dtls.Answer(transport) == DtlsRole.Client ? SdpSetup.Active : SdpSetup.Passive;
        RtpExtensionIdSet conflicts = HeaderExtensions.BundleConflicts(offer);
        ImmutableArray<SdpMediaDescription>.Builder media =
            ImmutableArray.CreateBuilder<SdpMediaDescription>(offer.Media.Length);
        ImmutableArray<NegotiatedMediaInfo>.Builder agreed =
            ImmutableArray.CreateBuilder<NegotiatedMediaInfo>(offer.Media.Length);
        foreach (SdpMediaDescription remote in offer.Media)
        {
            if (Refusal(offer, remote, agreed) is { } reason)
            {
                LogRefused(logger, remote.Kind, remote.Mid, reason);
                media.Add(sections.Refuse(remote, setup));
                continue;
            }

            // A section with no codec in common is rejected too (RFC 3264 section 6).
            MediaLine? line = streams.LineFor(remote.Mid, remote.Kind);
            AnswerCodecs? codecs = line is null
                ? null
                : AnswerCodecs.Match(remote.Codecs, line, options.PayloadFormats);
            if (line is null || codecs is not { Answered.IsEmpty: false })
            {
                LogNoCodec(logger, remote.Kind, remote.Mid);
                media.Add(sections.Refuse(remote, setup));
                continue;
            }

            media.Add(
                sections.Build(
                    remote.Mid,
                    line,
                    codecs.Answered,
                    setup,
                    remote.Direction.Answer(line.Direction)
                ) with
                {
                    // An answer carries these only when the offer did (RFC 5506, RFC 8888 section 6), and
                    // transport-wide feedback only where RFC 8888's, which is preferred, was not offered.
                    RtcpReducedSize = remote.RtcpReducedSize,
                    CongestionControlFeedback = remote.CongestionControlFeedback,
                    TransportWideFeedback = HeaderExtensions.AnswersTransportFeedback(remote),
                    Ecn = EcnNegotiation.Answer(remote.Ecn, ecn),
                    Extensions = HeaderExtensions.Answered(remote, conflicts, logger),
                    Protocol = remote.Protocol,
                }
            );
            agreed.Add(Accepted(remote, line, codecs.Answered, codecs.Offered));
        }

        // RFC 8842 section 5.3: tls-id only when the offer carried one.
        if (transport.TlsId is not null)
        {
            TagTlsId(media);
        }

        ImmutableArray<SdpMediaDescription> answered = media.DrainToImmutable();
        _local = Describe(answered, AnswerGroup(offer, answered));
        _agreed = Agree(offer, agreed.DrainToImmutable(), answered);
        return (_local, _agreed);
    }

    /// <summary>What the peer's answer to this side's last offer agrees.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>The agreement.</returns>
    public SessionAgreement Accept(SdpDescription answer)
    {
        ImmutableArray<NegotiatedMediaInfo>.Builder agreed =
            ImmutableArray.CreateBuilder<NegotiatedMediaInfo>(answer.Media.Length);
        foreach (SdpMediaDescription answered in answer.Media)
        {
            if (answered.Rejected || streams.LineFor(answered.Mid, answered.Kind) is not { } line)
            {
                LogNoCodec(logger, answered.Kind, answered.Mid);
                continue;
            }

            // What the answerer accepted, described as this side offered it under the same payload type.
            ImmutableArray<SdpCodec> offered = _local
                ?.Media.FirstOrDefault(m => m.Mid == answered.Mid)
                ?.Codecs
                ?? line.Codecs;
            var ours = ImmutableArray.CreateRange(
                answered.Codecs,
                static (theirs, offered) =>
                    offered.FirstOrDefault(c => c.PayloadType == theirs.PayloadType)
                        is { EncodingName: not null } own
                        ? own
                        : theirs,
                offered
            );
            agreed.Add(Accepted(answered, line, ours, answered.Codecs));
        }

        _agreed = Agree(answer, agreed.DrainToImmutable(), answer.Media);
        return _agreed;
    }

    // RFC 9143 section 7.3: a BUNDLE group only when the offer had one, of the sections accepted, the
    // answerer-tagged one first (section 7.3.1): the first of the offer's list accepted that is not bundle-only
    // in the offer, whose tag the answer's BUNDLE-tag then is.
    private static ImmutableArray<string> AnswerGroup(
        SdpDescription offer,
        ImmutableArray<SdpMediaDescription> answered
    )
    {
        if (offer.BundleGroup is not { } group)
        {
            return [];
        }

        ImmutableArray<string> accepted =
        [
            .. group.Where(mid => answered.Any(m => m.Mid == mid && !m.Rejected)),
        ];
        string? tagged = accepted.FirstOrDefault(mid =>
            offer.Media.Any(m => m.Mid == mid && !m.BundleOnly)
        );
        return tagged is null || accepted[0] == tagged
            ? accepted
            : [tagged, .. accepted.Where(mid => mid != tagged)];
    }

    private static NegotiatedMediaInfo Accepted(
        SdpMediaDescription remote,
        MediaLine line,
        ImmutableArray<SdpCodec> ours,
        ImmutableArray<SdpCodec> theirs
    ) =>
        new(remote.Kind, remote.Mid, line.LocalSsrc, ours, theirs)
        {
            SendLimitBitsPerSecond = remote.Bandwidth.MaximumRtpBitsPerSecond,
            RemoteTrack = remote.Track,
            RemoteCname = remote.Cname,
        };

    // Sections this side does not run are rejected as offered (RFC 3264 section 6): one already rejected; one
    // that is not RTP (a data channel); one without rtcp-mux, which JSEP's require policy refuses (RFC 9429
    // section 5.8, RFC 8834 section 4.5); a second of one kind, since sections must not share an SSRC (RFC 9143
    // section 9.2); and, with no BUNDLE group offered, every section after the first, as each would need a
    // transport of its own.
    private string? Refusal(
        SdpDescription offer,
        SdpMediaDescription remote,
        ImmutableArray<NegotiatedMediaInfo>.Builder agreed
    )
    {
        if (remote.Rejected)
        {
            return "rejected in the offer";
        }

        if (dtls.RefusesOffer)
        {
            return "the offer asks for a new DTLS association, which this connection does not make";
        }

        if (!remote.IsRtp)
        {
            return $"not RTP ({remote.Protocol})";
        }

        if (!remote.RtcpMux)
        {
            return "offered without rtcp-mux";
        }

        if (agreed.Any(a => a.Kind == remote.Kind))
        {
            return "a second section of its kind";
        }

        if (offer.BundleGroup is not { Length: > 0 } group)
        {
            return agreed.Count > 0 ? "not bundled, and only one transport runs" : null;
        }

        return group.Contains(remote.Mid, StringComparer.Ordinal)
            ? null
            : "outside the offered BUNDLE group, and only one transport runs";
    }

    [LoggerMessage(
        EventId = 1103,
        Level = LogLevel.Warning,
        Message = "The {Kind} section {Mid} is rejected: the peers share no codec for it."
    )]
    private static partial void LogNoCodec(ILogger logger, SdpMediaKind kind, string mid);

    [LoggerMessage(
        EventId = 1180,
        Level = LogLevel.Warning,
        Message = "The {Kind} section {Mid} is rejected: {Reason}"
    )]
    private static partial void LogRefused(
        ILogger logger,
        SdpMediaKind kind,
        string mid,
        string reason
    );

    private SdpDescription FirstOffer()
    {
        ImmutableArray<SdpMediaDescription>.Builder media =
            ImmutableArray.CreateBuilder<SdpMediaDescription>(streams.Lines.Length);
        foreach (MediaLine line in streams.Lines)
        {
            media.Add(
                sections.Build(line.Mid, line, line.Codecs, SdpSetup.ActPass, line.Direction) with
                {
                    RtcpMuxOnly = true,
                }
            );
        }

        TagTlsId(media);
        return Describe(
            media.DrainToImmutable(),
            ImmutableArray.CreateRange(streams.Lines, static l => l.Mid)
        );
    }

    // RFC 9429 section 5.2.2, RFC 3264 section 8: a later offer keeps the session's sections, their order and
    // tags, what each payload type and extension identifier stands for, the BUNDLE group and the sections
    // rejected; the credentials, SSRCs and setup are written anew. Once an answer stands, its rtcp-rsize decides
    // and rtcp-mux-only is left out.
    private SdpDescription Reoffer(SdpDescription standing)
    {
        bool answered = !_agreed.Media.IsEmpty;
        ImmutableArray<SdpMediaDescription>.Builder media =
            ImmutableArray.CreateBuilder<SdpMediaDescription>(standing.Media.Length);
        foreach (SdpMediaDescription section in standing.Media)
        {
            if (section.Rejected || streams.LineFor(section.Mid, section.Kind) is not { } line)
            {
                media.Add(sections.Refuse(section, SdpSetup.ActPass));
                continue;
            }

            media.Add(
                sections.Build(
                    section.Mid,
                    line,
                    section.Codecs,
                    SdpSetup.ActPass,
                    line.Direction
                ) with
                {
                    RtcpReducedSize = answered ? _agreed.ReducedSizeRtcp : section.RtcpReducedSize,
                    CongestionControlFeedback = section.CongestionControlFeedback,
                    TransportWideFeedback = section.TransportWideFeedback,
                    Extensions = section.Extensions,
                    Protocol = section.Protocol,
                    RtcpMuxOnly = !answered && section.RtcpMuxOnly,
                }
            );
        }

        TagTlsId(media);
        return Describe(media.DrainToImmutable(), standing.BundleGroup ?? []);
    }

    private SdpDescription Describe(
        ImmutableArray<SdpMediaDescription> media,
        ImmutableArray<string> bundle
    ) =>
        new()
        {
            Media = media,
            SessionId = _sessionId,
            SessionVersion = ++_sessionVersion,
            BundleGroup = bundle.IsEmpty ? null : bundle,
        };

    // RFC 8842 section 4: tls-id goes on the section carrying the transport, the first not rejected.
    private void TagTlsId(ImmutableArray<SdpMediaDescription>.Builder media)
    {
        for (int i = 0; i < media.Count; i++)
        {
            if (!media[i].Rejected)
            {
                media[i] = media[i] with { TlsId = dtls.LocalTlsId };
                return;
            }
        }
    }

    // What the exchange agreed, from the peer's side of the accepted sections; a refused one, as a data
    // channel's is, says nothing about media.
    private SessionAgreement Agree(
        SdpDescription remote,
        ImmutableArray<NegotiatedMediaInfo> media,
        ImmutableArray<SdpMediaDescription> answered
    )
    {
        ImmutableArray<SdpMediaDescription> theirs =
        [
            .. remote.Media.Where(m => media.Any(a => a.Mid == m.Mid)),
        ];
        var extensions = RtpExtensionMap.From(
            answered.Where(static m => !m.Rejected).SelectMany(static m => m.Extensions)
        );
        bool any = !theirs.IsEmpty;
        bool ccfb = any && theirs.All(static m => m.CongestionControlFeedback);
        return new SessionAgreement(remote, media, extensions)
        {
            SendsCryptex = options.Cryptex && any && theirs.All(static m => m.Cryptex),
            ReducedSizeRtcp = any && theirs.All(static m => m.RtcpReducedSize),
            CongestionControlFeedback = ccfb,
            TransportWideFeedback =
                any
                && !ccfb
                && extensions.TransportSequence != 0
                && theirs.All(static m => m.TransportWideFeedback),
            Ecn = ccfb
                ? EcnNegotiation.Agreed(
                    theirs.Select(static m => m.Ecn).FirstOrDefault(static e => e is not null),
                    ecn
                )
                : EcnCodepoint.NotEct,
            SendLimitBitsPerSecond = SendLimit(remote, media),
            PeerSignalsVoiceActivity = HeaderExtensions.SignalsVoiceActivity(remote),
        };
    }

    private long? SendLimit(SdpDescription remote, ImmutableArray<NegotiatedMediaInfo> media)
    {
        long? total = null;
        foreach (NegotiatedMediaInfo section in media)
        {
            if (streams.LineFor(section.Mid, section.Kind) is not { Direction.Sends: true })
            {
                continue;
            }

            if (section.SendLimitBitsPerSecond is not { } limit)
            {
                total = null;
                break;
            }

            long sum = total ?? 0;
            total = sum > long.MaxValue - limit ? long.MaxValue : sum + limit;
        }

        return (remote.Bandwidth.ConferenceTotal, total) switch
        {
            ({ } whole, { } sections) => Math.Min(whole, sections),
            ({ } whole, null) => whole,
            (null, var sections) => sections,
        };
    }
}
