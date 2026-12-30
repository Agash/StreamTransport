using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// Packetizes H.264 access units per RFC 6184 in non-interleaved mode: consecutive small NAL units share
/// a STAP-A packet, a NAL unit that fits alone is a single-NAL-unit packet, and a larger one is split into
/// FU-A fragments.
/// </summary>
public sealed class H264Packetizer() : NalUnitPacketizer(nalHeaderSize: 1, fragmentHeaderSize: 2)
{
    /// <inheritdoc/>
    /// <remarks>STAP-A: the F bit of any unit and the highest NRI, with type 24.</remarks>
    protected override void WriteAggregationHeader(Span<byte> header, ReadOnlySpan<byte> run)
    {
        int forbidden = 0;
        int nri = 0;
        foreach (Range range in new AnnexBNalUnits(run, startsWithNal: true))
        {
            forbidden |= run[range.Start] & 0x80;
            nri = Math.Max(nri, run[range.Start] & 0x60);
        }

        header[0] = (byte)(forbidden | nri | H264PayloadFormat.StapA);
    }

    /// <inheritdoc/>
    /// <remarks>FU indicator: the NAL's F and NRI bits with type 28. FU header: start, end, and the NAL's type.</remarks>
    protected override void WriteFragmentHeader(
        Span<byte> header,
        ReadOnlySpan<byte> nalHeader,
        bool first,
        bool last
    )
    {
        header[0] = (byte)((nalHeader[0] & 0xE0) | H264PayloadFormat.FuA);
        header[1] = (byte)((first ? 0x80 : 0) | (last ? 0x40 : 0) | (nalHeader[0] & 0x1F));
    }
}
