using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// Packetizes AV1 temporal units per the AOM "RTP Payload Format for AV1": OBUs travel without their
/// size fields as elements behind a one-byte aggregation header, several to a packet when they fit, and
/// an OBU larger than the room left continues in the next packet. Temporal delimiters, tile lists and
/// padding are left out, as the format requires.
/// </summary>
public sealed class Av1Packetizer : IRtpPacketizer
{
    private const int AggregationHeaderSize = 1;

    // The payload limit of the temporal unit being packetized.
    private int _maxPayloadSize;

    /// <summary>Splits a temporal unit in the low-overhead bitstream format into RTP payloads.</summary>
    /// <param name="frame">The temporal unit: OBUs, each but the last with a size field.</param>
    /// <param name="maxPayloadSize">The largest RTP payload in bytes; at least 3.</param>
    /// <param name="writer">Reusable payload storage; reset before writing.</param>
    /// <exception cref="InvalidDataException">An OBU runs past the end of the temporal unit.</exception>
    public void Packetize(ReadOnlySpan<byte> frame, int maxPayloadSize, RtpPayloadWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPayloadSize, AggregationHeaderSize + 2);
        _maxPayloadSize = maxPayloadSize;
        writer.Reset();

        int count = Obu.Count(frame);
        Obu[] obus = ArrayPool<Obu>.Shared.Rent(Math.Max(count, 1));
        Element[] elements = ArrayPool<Element>.Shared.Rent(count + 1);
        try
        {
            int kept = 0;
            bool sequenceHeader = false;
            foreach (Obu obu in Obu.Parse(frame, obus.AsSpan(0, count)))
            {
                if (obu.Type is not (Obu.TemporalDelimiter or Obu.TileList or Obu.Padding))
                {
                    obus[kept++] = obu;
                    sequenceHeader |= obu.Type == Obu.SequenceHeader;
                }
            }

            WritePackets(frame, obus.AsSpan(0, kept), elements, sequenceHeader, writer);
        }
        finally
        {
            ArrayPool<Obu>.Shared.Return(obus);
            ArrayPool<Element>.Shared.Return(elements);
        }
    }

    // Plans each packet with every element length-prefixed, then writes it; a packet of up to three
    // elements states its count in W and leaves the last length out, so it only ever comes out smaller.
    private void WritePackets(
        ReadOnlySpan<byte> temporalUnit,
        ReadOnlySpan<Obu> obus,
        Element[] elements,
        bool sequenceHeader,
        RtpPayloadWriter writer
    )
    {
        int obuIndex = 0;
        int obuOffset = 0;
        bool continues = false;
        bool first = true;
        while (obuIndex < obus.Length)
        {
            int room = _maxPayloadSize - AggregationHeaderSize;
            int planned = 0;
            bool fragmentEnds = false;
            while (obuIndex < obus.Length)
            {
                int remaining = obus[obuIndex].ElementSize - obuOffset;
                int whole = Leb128.Size((uint)remaining) + remaining;
                if (whole <= room)
                {
                    elements[planned++] = new Element(obuIndex, obuOffset, remaining);
                    room -= whole;
                    obuIndex++;
                    obuOffset = 0;
                    continue;
                }

                int part = Leb128.LargestFitting(room);
                if (part > 0)
                {
                    elements[planned++] = new Element(obuIndex, obuOffset, part);
                    obuOffset += part;
                    fragmentEnds = true;
                }

                break;
            }

            int withW = planned <= 3 ? planned : 0;
            int size = AggregationHeaderSize;
            for (int i = 0; i < planned; i++)
            {
                bool sized = withW == 0 || i < withW - 1;
                size += (sized ? Leb128.Size((uint)elements[i].Length) : 0) + elements[i].Length;
            }

            Span<byte> packet = writer.Add(size);
            packet[0] = (byte)(
                (continues ? 0x80 : 0)
                | (fragmentEnds ? 0x40 : 0)
                | (withW << 4)
                | (first && sequenceHeader ? 0x08 : 0)
            );
            int offset = AggregationHeaderSize;
            for (int i = 0; i < planned; i++)
            {
                Element element = elements[i];
                if (withW == 0 || i < withW - 1)
                {
                    offset += Leb128.Write((uint)element.Length, packet[offset..]);
                }

                obus[element.Obu]
                    .CopyElement(
                        temporalUnit,
                        element.Offset,
                        packet.Slice(offset, element.Length)
                    );
                offset += element.Length;
            }

            continues = fragmentEnds;
            first = false;
        }
    }

    private readonly record struct Element(int Obu, int Offset, int Length);
}
