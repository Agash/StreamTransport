namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// Packetizes the Annex-B access units of a NAL-unit codec (H.264, H.265 and their relatives) into RTP
/// payloads: consecutive NAL units that fit together share an aggregation packet, a NAL unit that fits
/// alone is a single-NAL-unit packet, and a larger one is split into fragmentation units. A codec supplies
/// its aggregation and fragmentation header layouts.
/// </summary>
internal abstract class NalUnitPacketizer : IRtpPacketizer
{
    private const int LengthSize = 2;

    private readonly int _nalHeaderSize;
    private readonly int _fragmentHeaderSize;

    // The payload limit of the frame being packetized.
    private int _maxPayloadSize;

    /// <summary>Initializes a new instance of the <see cref="NalUnitPacketizer"/> class: sets the codec's header sizes.</summary>
    /// <param name="nalHeaderSize">The size of the codec's NAL unit header, which an aggregation header matches.</param>
    /// <param name="fragmentHeaderSize">The size of the headers that open each fragmentation unit.</param>
    protected NalUnitPacketizer(int nalHeaderSize, int fragmentHeaderSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nalHeaderSize);
        ArgumentOutOfRangeException.ThrowIfLessThan(fragmentHeaderSize, nalHeaderSize);
        _nalHeaderSize = nalHeaderSize;
        _fragmentHeaderSize = fragmentHeaderSize;
    }

    /// <summary>Splits an Annex-B access unit into RTP payloads.</summary>
    /// <param name="frame">The access unit, NAL units separated by Annex-B start codes.</param>
    /// <param name="maxPayloadSize">The largest RTP payload in bytes; more than a fragment header.</param>
    /// <param name="writer">Reusable payload storage; reset before writing.</param>
    public void Packetize(ReadOnlySpan<byte> frame, int maxPayloadSize, RtpPayloadWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPayloadSize, _fragmentHeaderSize + 1);
        _maxPayloadSize = maxPayloadSize;
        writer.Reset();

        // Pending NAL units are consecutive in the access unit, so a run is a start, an end and a count.
        int runStart = 0;
        int runEnd = 0;
        int runCount = 0;
        int runPayload = 0;
        foreach (Range range in new AnnexBNalUnits(frame))
        {
            ReadOnlySpan<byte> nal = frame[range];
            if (nal.Length < _nalHeaderSize)
            {
                continue;
            }

            if (
                runCount > 0
                && _nalHeaderSize + runPayload + LengthSize + nal.Length <= _maxPayloadSize
            )
            {
                runEnd = range.End.Value;
                runCount++;
                runPayload += LengthSize + nal.Length;
                continue;
            }

            Flush(frame[runStart..runEnd], runCount, runPayload, writer);
            runCount = 0;
            if (nal.Length <= _maxPayloadSize)
            {
                (runStart, runEnd, runCount) = (range.Start.Value, range.End.Value, 1);
                runPayload = LengthSize + nal.Length;
            }
            else
            {
                Fragment(nal, writer);
            }
        }

        Flush(frame[runStart..runEnd], runCount, runPayload, writer);
    }

    /// <summary>Writes the header of an aggregation packet carrying a run of NAL units.</summary>
    /// <param name="header">The header, <c>nalHeaderSize</c> bytes.</param>
    /// <param name="run">The run in Annex-B form, opening with the first unit's header and no start code.</param>
    protected abstract void WriteAggregationHeader(Span<byte> header, ReadOnlySpan<byte> run);

    /// <summary>Writes the headers that open one fragmentation unit of a NAL unit.</summary>
    /// <param name="header">The headers, <c>fragmentHeaderSize</c> bytes.</param>
    /// <param name="nalHeader">The fragmented NAL unit's header.</param>
    /// <param name="first">Whether this is the first fragment.</param>
    /// <param name="last">Whether this is the last fragment.</param>
    protected abstract void WriteFragmentHeader(
        Span<byte> header,
        ReadOnlySpan<byte> nalHeader,
        bool first,
        bool last
    );

    // Sends a run: one unit alone as a single-NAL-unit packet, several as an aggregation packet.
    private void Flush(ReadOnlySpan<byte> run, int count, int payloadBytes, RtpPayloadWriter writer)
    {
        if (count == 0)
        {
            return;
        }

        if (count == 1)
        {
            run.CopyTo(writer.Add(run.Length));
            return;
        }

        Span<byte> packet = writer.Add(_nalHeaderSize + payloadBytes);
        WriteAggregationHeader(packet[.._nalHeaderSize], run);
        int offset = _nalHeaderSize;
        foreach (Range range in new AnnexBNalUnits(run, startsWithNal: true))
        {
            ReadOnlySpan<byte> nal = run[range];
            packet[offset] = (byte)(nal.Length >> 8);
            packet[offset + 1] = (byte)nal.Length;
            nal.CopyTo(packet[(offset + LengthSize)..]);
            offset += LengthSize + nal.Length;
        }
    }

    private void Fragment(ReadOnlySpan<byte> nal, RtpPayloadWriter writer)
    {
        ReadOnlySpan<byte> header = nal[.._nalHeaderSize];
        ReadOnlySpan<byte> data = nal[_nalHeaderSize..];
        int maxFragment = _maxPayloadSize - _fragmentHeaderSize;
        for (int offset = 0; offset < data.Length; )
        {
            int chunk = Math.Min(maxFragment, data.Length - offset);
            Span<byte> packet = writer.Add(_fragmentHeaderSize + chunk);
            WriteFragmentHeader(
                packet[.._fragmentHeaderSize],
                header,
                first: offset == 0,
                last: offset + chunk == data.Length
            );
            data.Slice(offset, chunk).CopyTo(packet[_fragmentHeaderSize..]);
            offset += chunk;
        }
    }
}
