using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// Reassembles H.265 access units per RFC 7798 without decoding order numbers: single NAL unit packets,
/// Aggregation Packets and Fragmentation Units, fed in sequence order. The access unit comes out in
/// Annex-B form on the marker bit. A fragmented NAL unit missing its first or last fragment is dropped.
/// </summary>
public sealed class H265Depacketizer : IRtpDepacketizer
{
    private readonly AnnexBAssembler _assembler = new();

    /// <inheritdoc/>
    public bool TryPush(ReadOnlySpan<byte> payload, bool marker, out EncodedFrameBuffer frame)
    {
        if (payload.Length >= 2)
        {
            switch (H265PayloadFormat.NalType(payload[0]))
            {
                case H265PayloadFormat.AggregationPacket:
                    foreach (ReadOnlySpan<byte> nal in new AggregatedNalUnits(payload[2..]))
                    {
                        _assembler.AppendNal(nal);
                    }

                    break;
                case H265PayloadFormat.FragmentationUnit when payload.Length >= 3:
                    byte header = payload[2];
                    if ((header & 0x80) != 0)
                    {
                        // The NAL header is the PayloadHdr with the original type restored.
                        _assembler.StartFragment([
                            (byte)((payload[0] & 0x81) | ((header & 0x3F) << 1)),
                            payload[1],
                        ]);
                    }

                    _assembler.AppendFragment(payload[3..]);
                    if ((header & 0x40) != 0)
                    {
                        _assembler.EndFragment();
                    }

                    break;
                case H265PayloadFormat.PaciPacket:
                    // PACI packets carry layered-coding information that is never negotiated.
                    break;
                default:
                    _assembler.AppendNal(payload);
                    break;
            }
        }

        return _assembler.TryComplete(marker, out frame);
    }

    /// <inheritdoc/>
    public void Dispose() => _assembler.Dispose();
}
