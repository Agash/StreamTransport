using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Srtp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Answers NACKs with retransmissions (RFC 4588) of the packets it keeps. Repairs go through the pacer ahead of new
/// video and inside the same budget (section 7).
/// </summary>
/// <param name="repairs">The retransmission streams.</param>
/// <param name="streams">This side's streams.</param>
/// <param name="ice">The path, whose round trip spaces repairs of one packet.</param>
/// <param name="clock">The connection's clock.</param>
/// <param name="queue">Takes a packet to send.</param>
internal sealed class Retransmitter(
    RepairStreams repairs,
    LocalStreams streams,
    IceSession ice,
    ConnectionClock clock,
    Action<PacedPacket> queue
)
{
    /// <summary>The original's sequence number in front of a repair's payload.</summary>
    public const int OriginalSequenceLength = sizeof(ushort);

    // Sent packets by the media SSRC their stream was set up with.
    private readonly ConcurrentDictionary<uint, RtpSendHistory> _sent = new();
    private volatile bool _enabled = true;

    /// <summary>
    /// Gets or sets a value indicating whether NACKs are answered: not when a repair could not arrive within the
    /// receiver's playout budget, which leaves it to FEC.
    /// </summary>
    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    /// <summary>Makes the packet that repairs another, in a pooled buffer with room for what follows.</summary>
    /// <param name="original">The packet.</param>
    /// <param name="rtx">The stream that carries the repair.</param>
    /// <param name="payloadType">The repair's payload type.</param>
    /// <param name="extra">More room after the packet, for padding.</param>
    /// <param name="length">The repair's length.</param>
    /// <returns>The buffer, the packet at <see cref="IceAgent.SendHeadroom"/>; null when it cannot be made.</returns>
    public static byte[]? Wrap(
        ReadOnlySpan<byte> original,
        RtxSender rtx,
        byte payloadType,
        int extra,
        out int length
    )
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(
            IceAgent.SendHeadroom
                + IceAgent.SendTailroom
                + original.Length
                + OriginalSequenceLength
                + extra
                + TransportSequencer.Room
                + SrtpSession.MaxProtectionOverhead
        );
        if (
            RtxStream.TryWrap(
                original,
                buffer.AsSpan(IceAgent.SendHeadroom),
                payloadType,
                rtx.Ssrc,
                rtxSequence: 0, // given as it leaves
                out length
            )
        )
        {
            return buffer;
        }

        ArrayPool<byte>.Shared.Return(buffer);
        return null;
    }

    /// <summary>Keeps a packet that leaves, where its stream is repaired.</summary>
    /// <param name="ssrc">The SSRC its stream was set up with.</param>
    /// <param name="sequence">Its sequence number.</param>
    /// <param name="packet">The packet, before a transport-wide number, as a repair takes one of its own.</param>
    public void Keep(uint ssrc, ushort sequence, ReadOnlySpan<byte> packet)
    {
        if (repairs.Sent.ContainsKey(ssrc))
        {
            _sent.GetOrAdd(ssrc, static _ => new RtpSendHistory()).Store(sequence, packet);
        }
    }

    /// <summary>
    /// Forgets every packet kept: a keyframe starts the stream anew, and repairs of what came before would arrive too
    /// late to play.
    /// </summary>
    public void Forget() => _sent.Clear();

    /// <summary>
    /// Notes a repair as it leaves: its original may be asked for again once this one had time to arrive.
    /// </summary>
    /// <param name="rtxSsrc">The SSRC the repair's stream was set up with.</param>
    /// <param name="payload">The repair's payload.</param>
    public void OnRepeated(uint rtxSsrc, ReadOnlySpan<byte> payload)
    {
        if (payload.Length < OriginalSequenceLength)
        {
            return;
        }

        foreach ((uint mediaSsrc, RtxSender rtx) in repairs.Sent)
        {
            if (rtx.Ssrc == rtxSsrc && _sent.TryGetValue(mediaSsrc, out RtpSendHistory? history))
            {
                history.OnRepeated(BinaryPrimitives.ReadUInt16BigEndian(payload), clock.Now);
            }
        }
    }

    /// <summary>Answers a NACK.</summary>
    /// <param name="wireSsrc">The stream, as it goes out.</param>
    /// <param name="lost">The packets it asks for.</param>
    public void OnNack(uint wireSsrc, List<ushort> lost)
    {
        // Feedback names the SSRC as it went out; the history keeps the one the stream was set up with.
        uint mediaSsrc = streams.SetupSsrc(wireSsrc);
        if (
            !Enabled
            || !repairs.Sent.TryGetValue(mediaSsrc, out RtxSender? rtx)
            || !_sent.TryGetValue(mediaSsrc, out RtpSendHistory? history)
        )
        {
            return;
        }

        TimeSpan spacing = ice.RepairRoundTrip / 2;
        Span<byte> held = stackalloc byte[RtpSendHistory.MaximumPacketLength];
        foreach (ushort sequence in lost)
        {
            if (
                history.TryTakeForRepeat(sequence, clock.Now, spacing, held, out int length)
                && TryGetRepairType(rtx, held[..length], out byte payloadType)
                && Wrap(held[..length], rtx, payloadType, extra: 0, out int repairLength)
                    is { } repair
            )
            {
                queue(
                    new PacedPacket(repair, repairLength, TrafficClass.Retransmission)
                    {
                        Offset = IceAgent.SendHeadroom,
                    }
                );
            }
        }
    }

    /// <summary>
    /// Copies out the largest of a repaired stream's newest packets: a frame's last fragment, often the newest
    /// packet, is usually small.
    /// </summary>
    /// <param name="window">How many of the newest packets to choose from.</param>
    /// <param name="destination">Where the packet goes.</param>
    /// <param name="length">Its length.</param>
    /// <param name="rtx">The stream that repairs it.</param>
    /// <param name="payloadType">The payload type its repair takes.</param>
    /// <returns>Whether there is one.</returns>
    public bool TryCopyLargestRecent(
        int window,
        Span<byte> destination,
        out int length,
        [NotNullWhen(true)] out RtxSender? rtx,
        out byte payloadType
    )
    {
        foreach ((uint mediaSsrc, RtxSender candidate) in repairs.Sent)
        {
            if (
                _sent.TryGetValue(mediaSsrc, out RtpSendHistory? history)
                && history.TryCopyLargestRecent(window, destination, out length)
                && TryGetRepairType(candidate, destination[..length], out payloadType)
            )
            {
                rtx = candidate;
                return true;
            }
        }

        length = 0;
        rtx = null;
        payloadType = 0;
        return false;
    }

    // A repair travels with the rtx payload type paired with the original's (RFC 4588 section 8.1).
    private static bool TryGetRepairType(
        RtxSender rtx,
        ReadOnlySpan<byte> packet,
        out byte payloadType
    )
    {
        payloadType = 0;
        return packet.Length >= RtpPacket.FixedHeaderLength
            && rtx.PayloadTypes.TryGetValue((byte)(packet[1] & 0x7F), out payloadType);
    }
}
