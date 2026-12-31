using System.Buffers.Binary;
using Agash.StreamTransport.Adaptation;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Finishes a packet as it leaves the pacer, before SRTP: its sequence number, its SSRC as it goes out, its pacer
/// exit and its transport-wide number; and lets retransmission and FEC take their copy. Not thread-safe: the pacer
/// sends one packet at a time.
/// </summary>
/// <param name="streams">This side's streams.</param>
/// <param name="clock">The connection's clock.</param>
/// <param name="sequencer">Transport-wide numbering.</param>
/// <param name="retransmitter">Keeps packets for NACKs.</param>
/// <param name="fec">Protects packets.</param>
/// <param name="queue">Takes a repair to send.</param>
internal sealed class RtpDeparture(
    LocalStreams streams,
    ConnectionClock clock,
    TransportSequencer sequencer,
    Retransmitter retransmitter,
    FecProtector fec,
    Action<PacedPacket> queue
)
{
    private readonly Dictionary<uint, ushort> _next = [];

    /// <summary>Finishes a packet.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="header">Its header, updated to what goes out.</param>
    /// <param name="payload">Its payload.</param>
    /// <param name="transportSequence">Its transport-wide number, if it carries one.</param>
    /// <returns>Its length now.</returns>
    public int Finish(
        PacedPacket packet,
        ref RtpHeader header,
        ReadOnlySpan<byte> payload,
        out ushort? transportSequence
    )
    {
        Span<byte> wire = packet.Buffer.AsSpan(packet.Offset);
        uint setup = header.Ssrc;
        if (packet.ExitMark is { } mark)
        {
            // The video-timing extension's pacer exit, counted from the frame's capture.
            BinaryPrimitives.WriteUInt16BigEndian(
                wire[mark.Position..],
                VideoTiming.Delta(ConnectionClock.NtpDifference(mark.CaptureNtp, clock.NtpNow))
            );
        }

        if (packet.Class == TrafficClass.Retransmission)
        {
            retransmitter.OnRepeated(setup, payload);
        }

        // RFC 3550 section 5.1: the number increments by one for each packet sent, so it is given here. A packet
        // dropped in the queue leaves no gap that would look like loss, and retransmissions and probes, which share
        // the RTX stream and pass each other in the queue, stay in order (RFC 4588 section 4).
        ushort sequence = Next(setup);
        BinaryPrimitives.WriteUInt16BigEndian(wire[2..], sequence);
        retransmitter.Keep(setup, sequence, packet.Packet.Span);
        header = header with { SequenceNumber = sequence, Ssrc = streams.Rewrite(wire, setup) };
        int length = packet.Length;
        transportSequence = sequencer.Stamp(wire, ref length);

        // The repair rides its own SSRC behind the group it protects.
        if (fec.OnLeaving(setup, wire[..length]) is { } repair)
        {
            queue(repair);
        }

        return length;
    }

    private ushort Next(uint ssrc)
    {
        ushort sequence = _next.TryGetValue(ssrc, out ushort next)
            ? next
            : SecureRandom.SequenceNumber();
        _next[ssrc] = (ushort)(sequence + 1);
        return sequence;
    }
}
