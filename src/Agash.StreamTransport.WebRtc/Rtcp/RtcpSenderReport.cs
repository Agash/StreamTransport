using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// An RTCP Sender Report (RFC 3550 §6.4.1). The <see cref="NtpTimestamp"/> / <see cref="RtpTimestamp"/>
/// pair is the wall-clock-to-RTP mapping a receiver uses to align streams (the anchor the playout clock
/// consumes when abs-capture-time is absent).
/// </summary>
public readonly record struct RtcpSenderReport(
    uint Ssrc,
    ulong NtpTimestamp,
    uint RtpTimestamp,
    uint SenderPacketCount,
    uint SenderOctetCount,
    ImmutableArray<RtcpReportBlock> ReportBlocks
)
{
    /// <summary>Parses the first Sender Report in an RTCP compound packet, if present.</summary>
    public static bool TryParse(ReadOnlySpan<byte> packet, out RtcpSenderReport report)
    {
        report = default;
        foreach (RtcpElement element in RtcpCompound.Enumerate(packet))
        {
            if (element.PacketType != RtcpPacketType.SenderReport || element.Body.Length < 24)
            {
                continue;
            }

            ReadOnlySpan<byte> body = element.Body;
            var blocks = new RtcpReportBlock[element.ReportCount];
            for (
                int i = 0;
                i < blocks.Length && 24 + ((i + 1) * RtcpReportBlock.Length) <= body.Length;
                i++
            )
            {
                blocks[i] = RtcpReportBlock.Read(body[(24 + (i * RtcpReportBlock.Length))..]);
            }

            report = new RtcpSenderReport(
                BinaryPrimitives.ReadUInt32BigEndian(body),
                BinaryPrimitives.ReadUInt64BigEndian(body[4..]),
                BinaryPrimitives.ReadUInt32BigEndian(body[12..]),
                BinaryPrimitives.ReadUInt32BigEndian(body[16..]),
                BinaryPrimitives.ReadUInt32BigEndian(body[20..]),
                ImmutableCollectionsMarshal.AsImmutableArray(blocks)
            );
            return true;
        }

        return false;
    }

    /// <summary>Serializes the sender report, returning the number of bytes written.</summary>
    public int Write(Span<byte> destination)
    {
        int count = ReportBlocks.Length;
        int length = 28 + (count * RtcpReportBlock.Length);
        destination[0] = (byte)(0x80 | count); // V=2, P=0, RC
        destination[1] = (byte)RtcpPacketType.SenderReport;
        BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)((length / 4) - 1));
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..], Ssrc);
        BinaryPrimitives.WriteUInt64BigEndian(destination[8..], NtpTimestamp);
        BinaryPrimitives.WriteUInt32BigEndian(destination[16..], RtpTimestamp);
        BinaryPrimitives.WriteUInt32BigEndian(destination[20..], SenderPacketCount);
        BinaryPrimitives.WriteUInt32BigEndian(destination[24..], SenderOctetCount);
        for (int i = 0; i < count; i++)
        {
            ReportBlocks[i].Write(destination[(28 + (i * RtcpReportBlock.Length))..]);
        }

        return length;
    }
}
