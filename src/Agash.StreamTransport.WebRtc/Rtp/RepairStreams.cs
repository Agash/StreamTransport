using System.Collections.Frozen;
using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// The retransmission streams an exchange agreed (RFC 4588): per line, an rtx codec on both sides for a media
/// codec. This side sends repairs of its media on its RTX SSRC with the rtx payload type paired with the
/// original's; it asks for repairs of the peer's media the peer announced an RTX SSRC for where both sides agreed
/// nack (RFC 4585 section 4.2), and reads repairs back by that SSRC.
/// </summary>
/// <remarks>
/// SFU-style WHEP servers answer without <c>a=ssrc</c> lines, so there the SSRCs are learned from the payload
/// types the section negotiated: the first packet on a media payload type is the section's stream, and the first
/// on that payload type's RTX type its retransmission stream.
/// </remarks>
/// <param name="streams">This side's streams.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class RepairStreams(LocalStreams streams, ILogger logger)
{
    private Configuration _agreed = Configuration.None;

    /// <summary>Gets the repairs this side sends, by the media SSRC a stream was set up with.</summary>
    public FrozenDictionary<uint, RtxSender> Sent => Volatile.Read(ref _agreed).Send;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement)
    {
        Dictionary<uint, RtxSender> send = [];
        Dictionary<uint, RtxReceiver> receive = [];
        HashSet<uint> repairable = [];
        List<UnsignalledStream> unsignalled = [];
        foreach (NegotiatedMediaInfo media in agreement.Media)
        {
            var rtxFor = media
                .Codecs.Where(static c => Rtx.Repairs(c) is not null)
                .ToDictionary(
                    static c => (byte)Rtx.Repairs(c).GetValueOrDefault(),
                    static c => (byte)c.PayloadType
                );
            if (rtxFor.Count == 0)
            {
                continue;
            }

            if (
                media.LocalSsrc != 0
                && streams.LineFor(media.Mid, media.Kind)?.RtxSsrc is { } localRtx
            )
            {
                send[media.LocalSsrc] = new RtxSender(localRtx, rtxFor.ToFrozenDictionary());
            }

            var originals = rtxFor.ToFrozenDictionary(static p => p.Value, static p => p.Key);
            bool nack = SessionAgreement.Agrees(media, "nack");
            SdpMediaDescription? section = agreement.RemoteSection(media.Mid);
            if (section is { Ssrc: { } remoteMedia, RtxSsrc: { } remoteRtx })
            {
                receive[remoteRtx] = new RtxReceiver(remoteMedia, originals);
                if (nack)
                {
                    _ = repairable.Add(remoteMedia);
                }
            }
            else if (section is { Ssrc: null, Direction: not SdpDirection.RecvOnly })
            {
                unsignalled.Add(new UnsignalledStream(media.Mid, originals, nack));
            }
        }

        Volatile.Write(
            ref _agreed,
            new Configuration(
                send.ToFrozenDictionary(),
                receive.ToFrozenDictionary(),
                repairable.ToFrozenSet(),
                [.. unsignalled]
            )
        );
        LogAgreed(logger, send.Count, receive.Count);
    }

    /// <summary>Whether lost packets of one of the peer's streams can be asked for.</summary>
    /// <param name="ssrc">The stream.</param>
    /// <returns>Whether they can.</returns>
    public bool IsRepairable(uint ssrc) => Volatile.Read(ref _agreed).Repairable.Contains(ssrc);

    /// <summary>Recognizes a packet of a retransmission stream, learning the streams a peer did not name.</summary>
    /// <param name="ssrc">The packet's SSRC.</param>
    /// <param name="payloadType">Its payload type.</param>
    /// <param name="mediaSsrc">The stream it repairs.</param>
    /// <param name="originalPayloadType">The payload type the original had.</param>
    /// <returns>Whether it is a repair.</returns>
    public bool TryRecognize(
        uint ssrc,
        byte payloadType,
        out uint mediaSsrc,
        out byte originalPayloadType
    )
    {
        Learn(ssrc, payloadType);
        if (
            Volatile.Read(ref _agreed).Receive.TryGetValue(ssrc, out RtxReceiver? receiver)
            && receiver.OriginalPayloadTypes.TryGetValue(payloadType, out originalPayloadType)
        )
        {
            mediaSsrc = receiver.MediaSsrc;
            return true;
        }

        mediaSsrc = 0;
        originalPayloadType = 0;
        return false;
    }

    [LoggerMessage(
        EventId = 1102,
        Level = LogLevel.Debug,
        Message = "Retransmission negotiated: this side repairs {Sent} streams and asks for repairs of {Received}."
    )]
    private static partial void LogAgreed(ILogger logger, int sent, int received);

    [LoggerMessage(
        EventId = 1177,
        Level = LogLevel.Information,
        Message = "Learned SSRC {Ssrc} as the {Stream} stream of section {Mid}, which the peer did not name"
    )]
    private static partial void LogLearned(ILogger logger, uint ssrc, string mid, string stream);

    // A description may be applied while a packet arrives: what was learned from the one before it is dropped then,
    // and the next packet teaches it again.
    private void Learn(uint ssrc, byte payloadType)
    {
        Configuration agreed = Volatile.Read(ref _agreed);
        for (int i = 0; i < agreed.Unsignalled.Length; i++)
        {
            UnsignalledStream stream = agreed.Unsignalled[i];
            if (
                stream.MediaSsrc is null
                && stream.OriginalPayloadTypes.Values.Contains(payloadType)
            )
            {
                Configuration learned = agreed with
                {
                    Repairable = stream.Nack ? [.. agreed.Repairable, ssrc] : agreed.Repairable,
                    Unsignalled = agreed.Unsignalled.SetItem(i, stream with { MediaSsrc = ssrc }),
                };
                Publish(agreed, learned, ssrc, stream.Mid, "media");
                return;
            }

            if (
                stream is { MediaSsrc: { } media, RtxLearned: false }
                && stream.OriginalPayloadTypes.ContainsKey(payloadType)
            )
            {
                Dictionary<uint, RtxReceiver> receive = new(agreed.Receive)
                {
                    [ssrc] = new RtxReceiver(media, stream.OriginalPayloadTypes),
                };
                Configuration learned = agreed with
                {
                    Receive = receive.ToFrozenDictionary(),
                    Unsignalled = agreed.Unsignalled.SetItem(i, stream with { RtxLearned = true }),
                };
                Publish(agreed, learned, ssrc, stream.Mid, "retransmission");
                return;
            }
        }
    }

    private void Publish(
        Configuration from,
        Configuration learned,
        uint ssrc,
        string mid,
        string stream
    )
    {
        if (Interlocked.CompareExchange(ref _agreed, learned, from) == from)
        {
            LogLearned(logger, ssrc, mid, stream);
        }
    }

    private sealed record Configuration(
        FrozenDictionary<uint, RtxSender> Send,
        FrozenDictionary<uint, RtxReceiver> Receive,
        FrozenSet<uint> Repairable,
        ImmutableArray<UnsignalledStream> Unsignalled
    )
    {
        public static Configuration None { get; } = new([], [], [], []);
    }
}
