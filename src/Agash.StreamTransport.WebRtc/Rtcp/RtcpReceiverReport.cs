using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>An RTCP Receiver Report (RFC 3550 §6.4.2).</summary>
public readonly record struct RtcpReceiverReport(
    uint Ssrc,
    ImmutableArray<RtcpReportBlock> ReportBlocks
)
{
    /// <summary>Parses the first Receiver Report in an RTCP compound packet, if present.</summary>
    public static bool TryParse(ReadOnlySpan<byte> packet, out RtcpReceiverReport report)
    {
        report = default;
        foreach (RtcpElement element in RtcpCompound.Enumerate(packet))
        {
            if (element.PacketType != RtcpPacketType.ReceiverReport || element.Body.Length < 4)
            {
                continue;
            }

            var blocks = new RtcpReportBlock[element.ReportCount];
            for (
                int i = 0;
                i < blocks.Length && 4 + ((i + 1) * RtcpReportBlock.Length) <= element.Body.Length;
                i++
            )
            {
                blocks[i] = RtcpReportBlock.Read(
                    element.Body[(4 + (i * RtcpReportBlock.Length))..]
                );
            }

            report = new RtcpReceiverReport(
                BinaryPrimitives.ReadUInt32BigEndian(element.Body),
                ImmutableCollectionsMarshal.AsImmutableArray(blocks)
            );
            return true;
        }

        return false;
    }

    /// <summary>Serializes the receiver report, returning the number of bytes written.</summary>
    public int Write(Span<byte> destination)
    {
        int count = ReportBlocks.Length;
        int length = 8 + (count * RtcpReportBlock.Length);
        destination[0] = (byte)(0x80 | count);
        destination[1] = (byte)RtcpPacketType.ReceiverReport;
        BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)((length / 4) - 1));
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..], Ssrc);
        for (int i = 0; i < count; i++)
        {
            ReportBlocks[i].Write(destination[(8 + (i * RtcpReportBlock.Length))..]);
        }

        return length;
    }
}
