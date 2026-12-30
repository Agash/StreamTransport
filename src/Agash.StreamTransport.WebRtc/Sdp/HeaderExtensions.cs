using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Rtp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// RTP header extensions in descriptions (RFC 8285): an offer maps the extensions this endpoint understands;
/// an answer keeps the offerer's identifier for each one it also understands and leaves out the rest
/// (section 7). The identifiers hold for the whole BUNDLE group (RFC 9143 section 12).
/// </summary>
internal static partial class HeaderExtensions
{
    // RFC 6464 section 4: this endpoint runs no voice activity detector, so it says the V bit is unused.
    private const string NoVoiceActivity = "vad=off";

    // An encrypted form's identifier is its plain one's plus this: the same in every section, as BUNDLE
    // requires, clear of the plain ones 1 to 7 and still in the one-byte range.
    private const int EncryptedIdOffset = 7;

    /// <summary>
    /// What an offer maps for a section: capture times for both kinds (lip sync), the transport-wide
    /// sequence number transport feedback needs and the MID every bundled section maps (RFC 9143 section
    /// 9.1); for audio the audio level (RFC 8834 section 5.2.2), and for video the orientation (section
    /// 5.2.5), the per-frame timing and the playout delay the sender asks for.
    /// </summary>
    /// <param name="kind">The section's kind.</param>
    /// <param name="encrypt">Whether to offer encrypted forms beside the plain ones (RFC 6904).</param>
    /// <returns>The mappings.</returns>
    public static ImmutableArray<SdpExtension> Offered(SdpMediaKind kind, bool encrypt)
    {
        ImmutableArray<SdpExtension> plain = PlainExtensions(kind);
        if (!encrypt)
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

    /// <summary>
    /// The answer's mappings: each offered extension this endpoint offers for the kind too, under the
    /// offerer's identifier, with the direction mirrored (RFC 8285 section 7). An extension offered both in
    /// the clear and encrypted (RFC 6904 section 4) is answered encrypted: every RFC 6904 endpoint can read
    /// that form, and it keeps the value from the path where Cryptex is not used.
    /// </summary>
    /// <param name="offer">The offered section.</param>
    /// <param name="bundleConflicts">Identifiers that name more than one extension in the BUNDLE group.</param>
    /// <param name="logger">Logging.</param>
    /// <returns>The mappings.</returns>
    public static ImmutableArray<SdpExtension> Answered(
        SdpMediaDescription offer,
        RtpExtensionIdSet bundleConflicts,
        ILogger logger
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
                LogConflictingExtension(logger, mapping.Id, mapping.Uri);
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

    /// <summary>
    /// Whether a description's sender sets the audio level's V bit: its mapping does not say <c>vad=off</c>, the
    /// default being on (RFC 6464 section 4).
    /// </summary>
    /// <param name="description">The description.</param>
    /// <returns>Whether it does.</returns>
    public static bool SignalsVoiceActivity(SdpDescription description) =>
        description
            .Media.SelectMany(static m => m.Extensions)
            .Select(static e => e.Uri == RtpExtensionUris.Encrypted ? RtpExtensionMap.Unwrap(e) : e)
            .Any(static level =>
                level is { Uri: RtpExtensionUris.AudioLevel, Attributes: var attributes }
                && !string.Equals(attributes?.Trim(), NoVoiceActivity, StringComparison.Ordinal)
            );

    // Transport feedback is answered only where the offer did not also offer RFC 8888, which is preferred.
    public static bool AnswersTransportFeedback(SdpMediaDescription offer) =>
        offer.TransportWideFeedback && !offer.CongestionControlFeedback;

    /// <summary>
    /// The identifiers an offer's BUNDLE group uses for more than one extension: ambiguous on the shared
    /// transport, so the answer leaves them out of every section (RFC 9143 section 12), as it does a duplicate
    /// within one (RFC 8285 section 6).
    /// </summary>
    /// <param name="offer">The offer.</param>
    /// <returns>The identifiers.</returns>
    public static RtpExtensionIdSet BundleConflicts(SdpDescription offer) =>
        offer.BundleGroup is { } group
            ? RtpExtensionMap.Conflicting(
                offer
                    .Media.Where(m => !m.Rejected && group.Contains(m.Mid, StringComparer.Ordinal))
                    .SelectMany(static m => m.Extensions)
            )
            : default;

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
        if (kind == SdpMediaKind.Video)
        {
            return
            [
                new SdpExtension(ids.AbsoluteCaptureTime, RtpExtensionUris.AbsoluteCaptureTime),
                new SdpExtension(ids.VideoTiming, RtpExtensionUris.VideoTiming),
                new SdpExtension(ids.PlayoutDelay, RtpExtensionUris.PlayoutDelay),
                new SdpExtension(ids.TransportSequence, RtpExtensionUris.TransportWideSequence),
                new SdpExtension(ids.Mid, RtpExtensionUris.Mid),
                new SdpExtension(ids.VideoOrientation, RtpExtensionUris.VideoOrientation),
            ];
        }

        return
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

    [LoggerMessage(
        EventId = 1193,
        Level = LogLevel.Warning,
        Message = "The offer maps header extension id {Id} to more than one extension; {Uri} is not used (RFC 8285 section 5)"
    )]
    private static partial void LogConflictingExtension(ILogger logger, int id, string uri);
}
