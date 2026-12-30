using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// Reassembles H.264 access units per RFC 6184 in non-interleaved mode: single NAL unit packets, STAP-A
/// and FU-A, fed in sequence order. The access unit comes out in Annex-B form on the marker bit. A
/// fragmented NAL unit missing its first or last fragment is dropped.
/// </summary>
public sealed class H264Depacketizer : IRtpDepacketizer
{
    private readonly AnnexBAssembler _assembler = new();

    /// <inheritdoc/>
    public bool TryPush(ReadOnlySpan<byte> payload, bool marker, out EncodedFrameBuffer frame)
    {
        if (!payload.IsEmpty)
        {
            switch (payload[0] & 0x1F)
            {
                case H264PayloadFormat.StapA:
                    foreach (ReadOnlySpan<byte> nal in new AggregatedNalUnits(payload[1..]))
                    {
                        _assembler.AppendNal(nal);
                    }

                    break;
                case H264PayloadFormat.FuA when payload.Length >= 2:
                    byte header = payload[1];
                    if ((header & 0x80) != 0)
                    {
                        _assembler.StartFragment([(byte)((payload[0] & 0xE0) | (header & 0x1F))]);
                    }

                    _assembler.AppendFragment(payload[2..]);
                    if ((header & 0x40) != 0)
                    {
                        _assembler.EndFragment();
                    }

                    break;
                case > 0 and < H264PayloadFormat.StapA:
                    _assembler.AppendNal(payload);
                    break;
                default:
                    // STAP-B, MTAP and FU-B belong to the interleaved mode, which is never negotiated.
                    break;
            }
        }

        return _assembler.TryComplete(marker, out frame);
    }

    /// <inheritdoc/>
    public void Dispose() => _assembler.Dispose();
}
