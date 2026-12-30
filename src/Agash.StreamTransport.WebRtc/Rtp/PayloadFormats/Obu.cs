using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>An OBU located in a temporal unit: its header bytes and where its payload lies.</summary>
internal readonly record struct Obu(
    byte Header,
    byte Extension,
    int PayloadStart,
    int PayloadLength
)
{
    public const int SequenceHeader = 1;
    public const int TemporalDelimiter = 2;
    public const int TileList = 8;
    public const int Padding = 15;

    public int Type => TypeOf(Header);

    public bool HasExtension => (Header & 0x04) != 0;

    // Its size as an RTP element: the header without a size field, then the payload.
    public int ElementSize => (HasExtension ? 2 : 1) + PayloadLength;

    public static int TypeOf(byte header) => (header >> 3) & 0xF;

    public static int Count(ReadOnlySpan<byte> temporalUnit)
    {
        int count = 0;
        for (int offset = 0; offset < temporalUnit.Length; count++)
        {
            offset = Next(temporalUnit, offset).End;
        }

        return count;
    }

    public static ReadOnlySpan<Obu> Parse(ReadOnlySpan<byte> temporalUnit, Span<Obu> into)
    {
        int offset = 0;
        int i = 0;
        for (; i < into.Length && offset < temporalUnit.Length; i++)
        {
            (into[i], offset) = Next(temporalUnit, offset);
        }

        return into[..i];
    }

    // Copies part of the element into a packet, clearing the size-field flag in the header.
    public void CopyElement(ReadOnlySpan<byte> temporalUnit, int offset, Span<byte> destination)
    {
        int headerSize = HasExtension ? 2 : 1;
        ReadOnlySpan<byte> header = [(byte)(Header & ~0x02), Extension];
        int written = 0;
        for (; offset < headerSize && written < destination.Length; offset++, written++)
        {
            destination[written] = header[offset];
        }

        temporalUnit
            .Slice(PayloadStart + offset - headerSize, destination.Length - written)
            .CopyTo(destination[written..]);
    }

    private static (Obu Obu, int End) Next(ReadOnlySpan<byte> temporalUnit, int offset)
    {
        byte header = temporalUnit[offset];
        bool extension = (header & 0x04) != 0;
        bool sized = (header & 0x02) != 0;
        int position = offset + 1 + (extension ? 1 : 0);
        if (position > temporalUnit.Length)
        {
            throw new InvalidDataException("An OBU header runs past the end of the temporal unit.");
        }

        byte extensionByte = extension ? temporalUnit[offset + 1] : (byte)0;
        int length = temporalUnit.Length - position;
        if (sized)
        {
            if (
                !Leb128.TryRead(temporalUnit[position..], out uint size, out int read)
                || size > (uint)(temporalUnit.Length - position - read)
            )
            {
                throw new InvalidDataException(
                    "An OBU's size runs past the end of the temporal unit."
                );
            }

            position += read;
            length = (int)size;
        }

        return (new Obu(header, extensionByte, position, length), position + length);
    }
}
