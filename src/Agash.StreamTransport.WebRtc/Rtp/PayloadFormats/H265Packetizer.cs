using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// Packetizes H.265 access units per RFC 7798: consecutive small NAL units share an Aggregation Packet,
/// a NAL unit that fits alone is a single-NAL-unit packet, and a larger one is split into Fragmentation
/// Units.
/// </summary>
public sealed class H265Packetizer() : NalUnitPacketizer(nalHeaderSize: 2, fragmentHeaderSize: 3)
{
    /// <inheritdoc/>
    /// <remarks>The F bit of any unit and the lowest LayerId and TemporalId of all of them, with type 48.</remarks>
    protected override void WriteAggregationHeader(Span<byte> header, ReadOnlySpan<byte> run)
    {
        int forbidden = 0;
        int layerId = 0x3F;
        int temporalId = 0x7;
        foreach (Range range in new AnnexBNalUnits(run, startsWithNal: true))
        {
            ReadOnlySpan<byte> nal = run[range];
            forbidden |= nal[0] & 0x80;
            layerId = Math.Min(layerId, ((nal[0] & 0x1) << 5) | (nal[1] >> 3));
            temporalId = Math.Min(temporalId, nal[1] & 0x7);
        }

        header[0] = (byte)(forbidden | (H265PayloadFormat.AggregationPacket << 1) | (layerId >> 5));
        header[1] = (byte)(((layerId & 0x1F) << 3) | temporalId);
    }

    /// <inheritdoc/>
    /// <remarks>PayloadHdr: the NAL header with type 49. FU header: start, end, and the NAL's type.</remarks>
    protected override void WriteFragmentHeader(
        Span<byte> header,
        ReadOnlySpan<byte> nalHeader,
        bool first,
        bool last
    )
    {
        header[0] = (byte)((nalHeader[0] & 0x81) | (H265PayloadFormat.FragmentationUnit << 1));
        header[1] = nalHeader[1];
        header[2] = (byte)(
            (first ? 0x80 : 0) | (last ? 0x40 : 0) | H265PayloadFormat.NalType(nalHeader[0])
        );
    }
}
