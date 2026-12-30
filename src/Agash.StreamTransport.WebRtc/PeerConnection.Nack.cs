using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Srtp;

namespace Agash.StreamTransport.WebRtc;

/// <content>
/// Receive-side loss recovery for <see cref="PeerConnection"/>: a NACK requester modelled on libwebrtc's
/// <c>modules/video_coding/nack_requester</c>. For each media stream that has an RTX partner configured (so the
/// peer can serve retransmissions), it tracks RTP sequence continuity, sends a Generic NACK (RFC 4585) the
/// instant a forward gap appears, resends still-missing sequences on a coarse interval, and - when a gap cannot
/// be recovered within the retry budget or the missing set overflows - falls back to a Picture Loss Indication
/// so the sender emits a fresh keyframe. Inbound RTX packets are unwrapped in <see cref="ReceiveRtp"/>; this
/// half decides <i>what</i> to ask for.
/// </content>
public sealed partial class PeerConnection
{
    // The round trip assumed before one is measured (kDefaultRtt), and the least time between two requests
    // for the same packet (kUpdateInterval).
    private static readonly TimeSpan _defaultRoundTrip = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan _minimumRequestInterval = TimeSpan.FromMilliseconds(20);

    private readonly Lock _nackGate = new();
    private readonly Dictionary<uint, MissingPackets> _missingPackets = [];

    // A repair takes a round trip, so one is asked for, and served, no more often than that.
    private TimeSpan RepairRoundTrip =>
        _iceAgent?.SelectedRoundTrip is { } measured && measured > TimeSpan.Zero
            ? measured
            : _defaultRoundTrip;

    /// <summary>
    /// Stops asking for the packets of a stream up to a sequence number, because a complete frame ends there
    /// and nothing before it is of use any more (libwebrtc's <c>NackRequester::ClearUpTo</c>).
    /// </summary>
    /// <param name="ssrc">The received stream's SSRC.</param>
    /// <param name="sequenceNumber">The frame's last sequence number.</param>
    public void ForgetMissing(uint ssrc, ushort sequenceNumber)
    {
        lock (_nackGate)
        {
            if (_missingPackets.TryGetValue(ssrc, out MissingPackets? stream))
            {
                stream.ClearUpTo(sequenceNumber);
            }
        }
    }

    // A retransmission leaves the pacer: its original may be asked for again once this one had time to arrive.
    private void NoteRepeated(uint rtxSsrc, ReadOnlySpan<byte> payload)
    {
        if (payload.Length < sizeof(ushort))
        {
            return;
        }

        foreach ((uint mediaSsrc, RtxSender rtx) in Volatile.Read(ref _rtx).Send)
        {
            if (
                rtx.Ssrc == rtxSsrc
                && _sendHistory.TryGetValue(mediaSsrc, out RtpSendHistory? history)
            )
            {
                history.OnRepeated(BinaryPrimitives.ReadUInt16BigEndian(payload), Now);
            }
        }
    }

    // An inbound packet on the RTX SSRC the peer announced for one of its media streams, with an rtx
    // payload type paired with one of that stream's: the media SSRC it repairs and the payload type the
    // original had.
    private bool TryRecognizeRtx(
        uint ssrc,
        byte payloadType,
        out uint mediaSsrc,
        out byte originalPayloadType
    )
    {
        if (
            Volatile.Read(ref _rtx).Receive.TryGetValue(ssrc, out RtxReceiver? receiver)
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

    // Note a received media sequence number. Fires an immediate NACK for any newly detected gap and a keyframe
    // request if the missing set overflows. Called on the receive thread for NACK-eligible media (has RTX).
    private void OnMediaSequence(uint mediaSsrc, ushort sequence)
    {
        bool keyframe;
        List<ushort> missing = _threadMissing ??= [];
        missing.Clear();
        lock (_nackGate)
        {
            if (!_missingPackets.TryGetValue(mediaSsrc, out MissingPackets? stream))
            {
                stream = new MissingPackets();
                _missingPackets[mediaSsrc] = stream;
            }

            stream.OnReceived(sequence, NowMicros(), missing, out keyframe);
        }

        if (missing.Count > 0)
        {
            SendNack(mediaSsrc, missing);
        }

        if (keyframe)
        {
            _ = AskForKeyframeAsync(mediaSsrc, CancellationToken.None);
        }
    }

    // Timer tick (driven from the congestion-feedback timer): resend still-missing sequences whose resend
    // interval has elapsed, and request a keyframe for any stream whose retry budget is exhausted.
    private void ProcessNackResends()
    {
        long now = NowMicros();
        long interval = Math.Max(
            RepairRoundTrip.Ticks / TimeSpan.TicksPerMicrosecond,
            _minimumRequestInterval.Ticks / TimeSpan.TicksPerMicrosecond
        );
        List<ushort> missing = _threadMissing ??= [];
        lock (_nackGate)
        {
            foreach ((uint mediaSsrc, MissingPackets stream) in _missingPackets)
            {
                missing.Clear();
                stream.GetDueResends(now, interval, missing, out bool keyframe);
                if (missing.Count > 0)
                {
                    SendNack(mediaSsrc, missing);
                }

                if (keyframe)
                {
                    _ = AskForKeyframeAsync(mediaSsrc, CancellationToken.None);
                }
            }
        }
    }

    private void SendNack(uint mediaSsrc, List<ushort> sequences)
    {
        OutgoingRtcp packet = BeginFeedback(12 + (sequences.Count * 4));
        packet.Advance(
            RtcpFeedback.BuildNack(
                packet.Free,
                FeedbackSenderFor(mediaSsrc),
                mediaSsrc,
                CollectionsMarshal.AsSpan(sequences)
            )
        );
        Interlocked.Add(ref _nackSequencesRequested, sequences.Count);
        _metrics.NackedSequences.Add(sequences.Count);
        _ = SendRtcpAsync(packet, "NACK", CancellationToken.None);
    }
}
