using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc;

/// <content>
/// RTP header extension negotiation for <see cref="PeerConnection"/> (RFC 8285): an offer maps the
/// extensions this endpoint understands; an answer keeps the offerer's identifier for each one it also
/// understands and leaves out the rest (section 7); only extensions both descriptions map are sent or read.
/// The identifiers hold for the whole BUNDLE group, so one map serves every section (RFC 8843 section 9.1).
/// </content>
public sealed partial class PeerConnection
{
    // RFC 6464 section 4: this endpoint runs no voice activity detector, so it says the V bit is unused.
    private const string NoVoiceActivity = "vad=off";

    // An encrypted form's identifier is its plain one's plus this: the same in every section, as BUNDLE requires
    // (RFC 8843 section 9.1), clear of the plain ones 1 to 7 and still in the one-byte range.
    private const int EncryptedIdOffset = 7;
    private RtpExtensionMap _extensions = RtpExtensionMap.None;
    private bool _sendCryptex;

    /// <summary>Gets the header extensions the two sides agreed, empty before negotiation completes.</summary>
    internal RtpExtensionMap NegotiatedExtensions => Volatile.Read(ref _extensions);

    /// <summary>
    /// Gets a value indicating whether the peer sets the audio level's V bit: its mapping does not say <c>vad=off</c>, the default
    /// being on (RFC 6464 section 4). False before a description arrives.
    /// </summary>
    internal bool PeerSignalsVoiceActivity { get; private set; }

    private static SdpExtension Encrypt(SdpExtension extension, int id) =>
        new(
            id,
            RtpExtensionUris.Encrypted,
            extension.Direction,
            extension.Attributes is { } attributes ? $"{extension.Uri} {attributes}" : extension.Uri
        );

    private static ImmutableArray<SdpExtension> PlainExtensions(SdpMediaKind kind)
    {
        RtpExtensionMap ids = RtpExtensionMap.Offered;
        return kind == SdpMediaKind.Video
            ?
            [
                new SdpExtension(ids.AbsoluteCaptureTime, RtpExtensionUris.AbsoluteCaptureTime),
                new SdpExtension(ids.VideoTiming, RtpExtensionUris.VideoTiming),
                new SdpExtension(ids.PlayoutDelay, RtpExtensionUris.PlayoutDelay),
                new SdpExtension(ids.TransportSequence, RtpExtensionUris.TransportWideSequence),
                new SdpExtension(ids.Mid, RtpExtensionUris.Mid),
                new SdpExtension(ids.VideoOrientation, RtpExtensionUris.VideoOrientation),
            ]
            :
            [
                new SdpExtension(ids.AbsoluteCaptureTime, RtpExtensionUris.AbsoluteCaptureTime),
                new SdpExtension(ids.TransportSequence, RtpExtensionUris.TransportWideSequence),
                new SdpExtension(ids.Mid, RtpExtensionUris.Mid),
                new SdpExtension(
                    ids.AudioLevel,
                    RtpExtensionUris.AudioLevel,
                    Attributes: NoVoiceActivity
                ),
            ];
    }

    // Transport feedback is answered only where the offer did not also offer RFC 8888, which is preferred.
    private static bool AnswersTransportFeedback(SdpMediaDescription offer) =>
        offer.TransportWideFeedback && !offer.CongestionControlFeedback;

    [LoggerMessage(
        EventId = 1193,
        Level = LogLevel.Warning,
        Message = "The offer maps header extension id {Id} to more than one extension; {Uri} is not used (RFC 8285 section 5)"
    )]
    private static partial void LogConflictingExtension(ILogger logger, int id, string uri);

    // What an offer maps for a section: capture times for both kinds (lip sync), the transport-wide
    // sequence number transport feedback needs and the MID every bundled section maps (RFC 9143 section
    // 9.1); for audio the audio level (RFC 8834 section 5.2.2), and for video the orientation (section
    // 5.2.5), the per-frame timing and the playout delay the sender asks for.
    private ImmutableArray<SdpExtension> OfferedExtensions(SdpMediaKind kind)
    {
        ImmutableArray<SdpExtension> plain = PlainExtensions(kind);
        if (!_options.EncryptHeaderExtensions)
        {
            return plain;
        }

        // RFC 6904 section 4: the encrypted forms of the extensions that tell about the media, under
        // identifiers of their own beside the plain ones; the answer keeps one of each.
        ImmutableArray<SdpExtension>.Builder offered = ImmutableArray.CreateBuilder<SdpExtension>(
            plain.Length * 2
        );
        offered.AddRange(plain);
        foreach (SdpExtension extension in plain)
        {
            if (
                extension.Uri
                is RtpExtensionUris.AudioLevel
                    or RtpExtensionUris.AbsoluteCaptureTime
                    or RtpExtensionUris.VideoTiming
            )
            {
                offered.Add(Encrypt(extension, extension.Id + EncryptedIdOffset));
            }
        }

        return offered.DrainToImmutable();
    }

    // RFC 9335 section 4: Cryptex goes out only when the peer receives it in every RTP section, which BUNDLE
    // requires of it anyway; packets this side reads carry their own marking.
    // RFC 6904 section 4: the elements the agreed map encrypts, both ways.
    private void NoteEncryptedExtensions()
    {
        if (_srtp is { } srtp)
        {
            srtp.EncryptedExtensions = Volatile.Read(ref _extensions).Encrypted;
        }
    }

    private void NoteCryptex(SdpDescription remote)
    {
        List<SdpMediaDescription> rtp =
        [
            .. remote.Media.Where(static m => !m.Rejected && m.Codecs.Length > 0),
        ];
        _sendCryptex = _options.Cryptex && rtp.Count > 0 && rtp.TrueForAll(static m => m.Cryptex);
        if (_srtp is { } srtp)
        {
            srtp.SendCryptex = _sendCryptex;
        }
    }

    private void NoteVoiceActivity(SdpDescription remote) =>
        PeerSignalsVoiceActivity = remote.Media.Any(m =>
            m.Extensions.Any(e =>
                (e.Uri == RtpExtensionUris.Encrypted ? RtpExtensionMap.Unwrap(e) : e) is { } level
                && level.Uri == RtpExtensionUris.AudioLevel
                && !string.Equals(
                    level.Attributes?.Trim(),
                    NoVoiceActivity,
                    StringComparison.Ordinal
                )
            )
        );

    // The answer's mappings: each offered extension this endpoint offers for the kind too, under the
    // offerer's identifier, with the direction mirrored (RFC 8285 section 7). An extension offered both in
    // the clear and encrypted (RFC 6904 section 4) is answered encrypted: every RFC 6904 endpoint can read
    // that form, and it keeps the value from the path where Cryptex is not used.
    private ImmutableArray<SdpExtension> AnsweredExtensions(
        SdpMediaDescription offer,
        RtpExtensionIdSet bundleConflicts
    )
    {
        ImmutableArray<SdpExtension> ours = PlainExtensions(offer.Kind);
        HashSet<string> encryptedOffered = [with(StringComparer.Ordinal)];
        foreach (SdpExtension offered in offer.Extensions)
        {
            if (
                offered.Uri == RtpExtensionUris.Encrypted
                && offered.Direction != SdpDirection.Inactive
                && RtpExtensionMap.Unwrap(offered) is { } inner
            )
            {
                _ = encryptedOffered.Add(inner.Uri);
            }
        }

        RtpExtensionIdSet conflicting = RtpExtensionMap.Conflicting(offer.Extensions);
        ImmutableArray<SdpExtension>.Builder answered = ImmutableArray.CreateBuilder<SdpExtension>(
            offer.Extensions.Length
        );
        foreach (SdpExtension mapping in offer.Extensions)
        {
            if (conflicting.Contains(mapping.Id) || bundleConflicts.Contains(mapping.Id))
            {
                LogConflictingExtension(_logger, mapping.Id, mapping.Uri);
                continue;
            }

            bool encrypted = mapping.Uri == RtpExtensionUris.Encrypted;
            SdpExtension? unwrapped = encrypted ? RtpExtensionMap.Unwrap(mapping) : mapping;
            if (
                unwrapped is not { } offered
                || (!encrypted && encryptedOffered.Contains(offered.Uri))
            )
            {
                continue;
            }

            if (
                offered.Id is >= 1 and <= 255
                && offered.Direction != SdpDirection.Inactive
                && ours.Any(o => o.Uri == offered.Uri)
                && (
                    offered.Uri != RtpExtensionUris.TransportWideSequence
                    || AnswersTransportFeedback(offer)
                )
            )
            {
                SdpExtension own = ours.First(o => o.Uri == offered.Uri);
                answered.Add(
                    mapping with
                    {
                        // The attributes describe what this side sends: its own, never the offerer's.
                        Attributes = encrypted
                            ? Encrypt(own, mapping.Id).Attributes
                            : own.Attributes,
                        Direction = offered.Direction switch
                        {
                            SdpDirection.SendOnly => SdpDirection.RecvOnly,
                            SdpDirection.RecvOnly => SdpDirection.SendOnly,
                            { } same => same,
                            null => null,
                        },
                    }
                );
            }
        }

        return answered.DrainToImmutable();
    }

    // The agreed map: the extensions the answer kept, across every section it accepted.
    private void AgreeExtensions(SdpDescription answer)
    {
        Volatile.Write(
            ref _extensions,
            RtpExtensionMap.From(answer.Media.Where(m => !m.Rejected).SelectMany(m => m.Extensions))
        );
        NoteEncryptedExtensions();
    }
}
