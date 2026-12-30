using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>Unsigned LEB128, the variable-length integers of AV1 and its RTP payload format.</summary>
internal static class Leb128
{
    public const int MaxSize = 5;

    public static int Size(uint value)
    {
        int size = 1;
        while (value >= 0x80)
        {
            value >>= 7;
            size++;
        }

        return size;
    }

    public static int Write(uint value, Span<byte> destination)
    {
        int i = 0;
        while (value >= 0x80)
        {
            destination[i++] = (byte)(value | 0x80);
            value >>= 7;
        }

        destination[i++] = (byte)value;
        return i;
    }

    public static bool TryRead(ReadOnlySpan<byte> source, out uint value, out int read)
    {
        value = 0;
        for (read = 0; read < Math.Min(source.Length, MaxSize); read++)
        {
            value |= (uint)(source[read] & 0x7F) << (7 * read);
            if ((source[read] & 0x80) == 0)
            {
                read++;
                return true;
            }
        }

        return false;
    }

    // The most element bytes that fit in room together with their own length prefix; zero when none do.
    public static int LargestFitting(int room)
    {
        int part = room - Size((uint)Math.Max(room, 0));
        while (part > 0 && Size((uint)part) + part > room)
        {
            part--;
        }

        return Math.Max(part, 0);
    }
}
