using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>Reads what the connection's descriptions agreed.</summary>
internal static partial class MediaAgreement
{
    /// <summary>Reads it from the sections both sides accepted.</summary>
    /// <param name="sections">The sections both sides accepted.</param>
    /// <param name="offer">What this side offered.</param>
    /// <param name="formats">The registered payload formats.</param>
    /// <param name="logger">Logging.</param>
    /// <returns>What was agreed.</returns>
    public static AgreedMedia Read(
        ImmutableArray<NegotiatedMediaInfo> sections,
        MediaOffer offer,
        RtpPayloadFormatRegistry formats,
        ILogger logger
    )
    {
        AgreedTrack? video = offer.Video is null
            ? null
            : Track(sections, SdpMediaKind.Video, formats, logger);
        AgreedTrack? audio = offer.Audio is null
            ? null
            : Track(sections, SdpMediaKind.Audio, formats, logger);
        return new AgreedMedia(
            new NegotiatedMedia(
                video is null ? null : Describe(video, offer.Video is { Sends: true }),
                audio is null ? null : Describe(audio),
                Synchronized(video?.Section, audio?.Section)
            ),
            video,
            audio
        );
    }

    /// <summary>
    /// Whether the peer's audio and video play out in sync. RFC 3550 section 6.5.1: sources are synchronized only
    /// under one CNAME. RFC 8830 section 1: tracks the peer puts in one MediaStream play out in sync, and tracks it
    /// puts in different ones, or in none, need not.
    /// </summary>
    /// <param name="video">The video section.</param>
    /// <param name="audio">The audio section.</param>
    /// <returns>Whether they do.</returns>
    public static bool Synchronized(NegotiatedMediaInfo? video, NegotiatedMediaInfo? audio)
    {
        if (video is null || audio is null)
        {
            return true;
        }

        if (
            video.RemoteCname is { } videoName
            && audio.RemoteCname is { } audioName
            && videoName != audioName
        )
        {
            return false;
        }

        return video.RemoteTrack is not { } videoTrack
            || audio.RemoteTrack is not { } audioTrack
            || (videoTrack.StreamId is { } stream && stream == audioTrack.StreamId);
    }

    private static AgreedTrack? Track(
        ImmutableArray<NegotiatedMediaInfo> sections,
        SdpMediaKind kind,
        RtpPayloadFormatRegistry formats,
        ILogger logger
    )
    {
        if (sections.FirstOrDefault(s => s.Kind == kind) is not { } section)
        {
            return null;
        }

        // The first media codec; retransmission and FEC codecs repair it and are not candidates.
        int first = section
            .Codecs.ToList()
            .FindIndex(static c => !Rtx.IsRtx(c) && !FlexFec.IsFlexFec(c));
        if (first < 0)
        {
            return null;
        }

        SdpCodec local = section.Codecs[first];
        if (!formats.TryGet(local, out RtpPayloadFormat? format))
        {
            LogUnknownCodec(logger, local.EncodingName);
            return null;
        }

        LogNegotiated(logger, kind, local.EncodingName, local.PayloadType);
        return new AgreedTrack(section, format, local, section.RemoteCodecs[first]);
    }

    private static NegotiatedVideo Describe(AgreedTrack track, bool sends)
    {
        VideoCodecId codec = new(track.Local.EncodingName);
        string? theirs = track.Remote.FormatParameters;
        ImmutableArray<AlphaLayout> ourAlpha = FormatParameters.AlphaLayouts(
            track.Local.FormatParameters
        );
        ImmutableArray<AlphaLayout> theirAlpha = FormatParameters.AlphaLayouts(theirs);
        return new NegotiatedVideo(
            new VideoCodecFormat(codec, SendParameters(codec, theirs)),
            new VideoCodecFormat(codec, CodecParameters(theirs)),
            // The sender orders the ways, whether it offered or answered.
            sends
                ? FormatParameters.ChooseAlpha(ourAlpha, theirAlpha)
                : FormatParameters.ChooseAlpha(theirAlpha, ourAlpha),
            track.Section.SendLimitBitsPerSecond,
            track.Section.RemoteTrack
        );
    }

    private static NegotiatedAudio Describe(AgreedTrack track) =>
        new(
            new AudioCodecFormat(
                new AudioCodecId(track.Local.EncodingName),
                CodecParameters(track.Local.FormatParameters)
            ),
            track.Section.SendLimitBitsPerSecond,
            track.Section.RemoteTrack
        );

    // What the receiver declared, for the encoder: an H.264 peer that names no profile takes Baseline
    // (RFC 6184), which the encoder must then keep to.
    private static ImmutableSortedDictionary<string, string> SendParameters(
        VideoCodecId codec,
        string? fmtp
    )
    {
        ImmutableSortedDictionary<string, string> parameters = CodecParameters(fmtp);
        return
            codec == VideoCodecId.H264 && !parameters.ContainsKey(H264ProfileLevelId.ParameterName)
            ? parameters.Add(
                H264ProfileLevelId.ParameterName,
                H264ProfileLevelId.Default.ToString()
            )
            : parameters;
    }

    // The codec's own parameters, without the ones this library adds about the stream.
    private static ImmutableSortedDictionary<string, string> CodecParameters(string? fmtp) =>
        FormatParameters.Parse(fmtp).Remove(FormatParameters.AlphaName);

    [LoggerMessage(
        1161,
        LogLevel.Information,
        "Negotiated {Kind} codec {Codec} (payload type {PayloadType})."
    )]
    private static partial void LogNegotiated(
        ILogger logger,
        SdpMediaKind kind,
        string codec,
        int payloadType
    );

    [LoggerMessage(
        1162,
        LogLevel.Warning,
        "The negotiated codec {Codec} has no registered payload format; its media is not used."
    )]
    private static partial void LogUnknownCodec(ILogger logger, string codec);
}
