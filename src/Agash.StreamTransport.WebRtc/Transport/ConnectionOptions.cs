using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Turn;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>What a session's offer and options ask of its peer connection.</summary>
/// <param name="options">The transport's options.</param>
/// <param name="formats">The registered RTP payload formats.</param>
internal sealed class ConnectionOptions(
    WebRtcTransportOptions options,
    RtpPayloadFormatRegistry formats
)
{
    private const int FirstVideoPayloadType = 96;
    private const int FirstAudioPayloadType = 111;

    /// <summary>
    /// ICE's timings: as given, or libwebrtc's with the receiving timeout set to the path failover time and a
    /// standby path checked at twice that, so the path media moves to was heard from recently.
    /// </summary>
    /// <param name="options">The transport's options.</param>
    /// <returns>The timings; null for the defaults.</returns>
    public static IceTimings? IceTimingsFor(WebRtcTransportOptions options) =>
        options.IceTimings
        ?? (
            options.PathFailover is { } failover
                ? IceTimings.Default with
                {
                    ReceivingTimeout = failover,
                    StandbyPingInterval =
                        failover * 2 > TimeSpan.FromSeconds(1)
                            ? failover * 2
                            : TimeSpan.FromSeconds(1),
                }
                : null
        );

    /// <summary>The connection's options.</summary>
    /// <param name="offer">The media offered.</param>
    /// <param name="stun">The STUN servers.</param>
    /// <param name="turn">The TURN servers.</param>
    /// <returns>The options.</returns>
    public PeerConnectionOptions For(
        MediaOffer offer,
        ImmutableArray<IPEndPoint> stun,
        ImmutableArray<TurnServer> turn
    )
    {
        ImmutableArray<MediaLine>.Builder lines = ImmutableArray.CreateBuilder<MediaLine>(2);
        if (offer.Audio is { } audio)
        {
            lines.Add(AudioLine(audio));
        }

        if (offer.Video is { } video)
        {
            lines.Add(VideoLine(video));
        }

        return new PeerConnectionOptions
        {
            Media = lines.DrainToImmutable(),
            PayloadFormats = formats,
            StunServers = stun,
            TurnServers = turn,
            IceTransportPolicy = options.IceTransportPolicy,
            IncludeLoopback = options.IncludeLoopbackCandidates,
            LocalAddressPreferences = options.LocalAddressPreferences,
            SocketFactory = options.SocketFactory,
            RepairOverStandby = options.RepairOverSecondPath,
            IceTimings = IceTimingsFor(options),
            PlayoutBudget = options.RequestedPlayoutDelay?.Maximum,
            Cryptex = options.Cryptex,
            EncryptHeaderExtensions = options.EncryptHeaderExtensions,
            NetworkPriority = options.NetworkPriority,
            PathMtu = options.PathMtu,
            CircuitBreaker = options.CircuitBreaker,
            Recovery = options.Recovery,
        };
    }

    private static SdpDirection Direction(bool sends, bool receives) =>
        (sends, receives) switch
        {
            (true, false) => SdpDirection.SendOnly,
            (false, true) => SdpDirection.RecvOnly,
            _ => SdpDirection.SendRecv,
        };

    // Each codec a payload format exists for, in the offer's order.
    private MediaLine AudioLine(AudioOffer audio)
    {
        ImmutableArray<SdpCodec>.Builder codecs = ImmutableArray.CreateBuilder<SdpCodec>();
        int payloadType = FirstAudioPayloadType;
        foreach (AudioCodecFormat codec in audio.Codecs)
        {
            if (
                formats.TryGet(codec.Codec.Name, out RtpPayloadFormat? format)
                && format.Kind == SdpMediaKind.Audio
            )
            {
                foreach (string? parameters in format.FormatParameterSets)
                {
                    codecs.Add(format.ToSdpCodec(payloadType++, parameters));
                }
            }
        }

        return new MediaLine(
            "0",
            SdpMediaKind.Audio,
            SecureRandom.Ssrc(),
            codecs.DrainToImmutable()
        )
        {
            Direction = Direction(audio.Sends, audio.Receives),
            MaximumReceiveBitsPerSecond = audio.MaximumReceiveBitsPerSecond,
        };
    }

    private MediaLine VideoLine(VideoOffer video)
    {
        ImmutableArray<SdpCodec>.Builder codecs = ImmutableArray.CreateBuilder<SdpCodec>();
        int payloadType = FirstVideoPayloadType;
        foreach (VideoCodecOffer codec in video.Codecs)
        {
            if (
                !formats.TryGet(codec.Format.Codec.Name, out RtpPayloadFormat? format)
                || format.Kind != SdpMediaKind.Video
            )
            {
                continue;
            }

            foreach (string? parameters in format.FormatParameterSets)
            {
                var offered = format.ToSdpCodec(payloadType++, parameters);
                if (!codec.Alpha.IsEmpty)
                {
                    offered = offered with
                    {
                        FormatParameters = FormatParameters.Append(
                            offered.FormatParameters,
                            FormatParameters.AlphaName,
                            FormatParameters.AlphaValue(codec.Alpha)
                        ),
                    };
                }

                codecs.Add(offered);

                // Its retransmissions, on a payload type of their own (RFC 4588).
                codecs.Add(Rtx.For(payloadType++, offered.PayloadType, offered.ClockRate));
            }
        }

        // FlexFEC (RFC 8627): received whenever the peer sends it; sent when asked for.
        codecs.Add(FlexFec.Codec(payloadType));
        return new MediaLine(
            "1",
            SdpMediaKind.Video,
            SecureRandom.Ssrc(),
            codecs.DrainToImmutable()
        )
        {
            RtxSsrc = SecureRandom.Ssrc(),
            FecSsrc = options.ForwardErrorCorrection && video.Sends ? SecureRandom.Ssrc() : null,
            Direction = Direction(video.Sends, video.Receives),
            MaximumReceiveBitsPerSecond = video.MaximumReceiveBitsPerSecond,
        };
    }
}
