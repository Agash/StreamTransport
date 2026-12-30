using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// Reassembles AV1 temporal units per the AOM "RTP Payload Format for AV1", fed in sequence order. The
/// temporal unit comes out on the marker bit in the low-overhead bitstream format, opened by a temporal
/// delimiter and with a size field on every OBU. An OBU missing its first or last fragment is dropped.
/// </summary>
public sealed class Av1Depacketizer : IRtpDepacketizer
{
    private const int InitialSize = 64 * 1024;

    private byte[] _temporalUnit = ArrayPool<byte>.Shared.Rent(InitialSize);
    private int _length;
    private byte[] _fragment = ArrayPool<byte>.Shared.Rent(InitialSize);
    private int _fragmentLength = -1;

    /// <inheritdoc/>
    public bool TryPush(ReadOnlySpan<byte> payload, bool marker, out EncodedFrameBuffer frame)
    {
        if (!payload.IsEmpty)
        {
            ReadElements(payload);
        }

        if (!marker)
        {
            frame = default;
            return false;
        }

        _fragmentLength = -1;
        frame = new EncodedFrameBuffer(_temporalUnit, _length);
        _temporalUnit = ArrayPool<byte>.Shared.Rent(Math.Max(InitialSize, _length));
        _length = 0;
        return true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_temporalUnit.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_temporalUnit);
            ArrayPool<byte>.Shared.Return(_fragment);
            _temporalUnit = [];
            _fragment = [];
        }
    }

    private static void Grow(ref byte[] buffer, ref int length, ReadOnlySpan<byte> data)
    {
        if (length + data.Length > buffer.Length)
        {
            byte[] grown = ArrayPool<byte>.Shared.Rent(
                Math.Max(buffer.Length * 2, length + data.Length)
            );
            buffer.AsSpan(0, length).CopyTo(grown);
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = grown;
        }

        data.CopyTo(buffer.AsSpan(length));
        length += data.Length;
    }

    private void ReadElements(ReadOnlySpan<byte> payload)
    {
        bool continuesFromLast = (payload[0] & 0x80) != 0;
        bool continuesIntoNext = (payload[0] & 0x40) != 0;
        Av1Elements.Enumerator elements = new Av1Elements(payload).GetEnumerator();
        bool first = true;
        while (elements.MoveNext())
        {
            ReadOnlySpan<byte> element = elements.Current;
            bool endsWithFragment = elements.IsLast && continuesIntoNext;
            if (first && continuesFromLast)
            {
                // A continuation with no fragment in progress lost its first part.
                if (_fragmentLength >= 0)
                {
                    AppendFragment(element);
                    if (!endsWithFragment)
                    {
                        AppendObu(_fragment.AsSpan(0, _fragmentLength));
                        _fragmentLength = -1;
                    }
                }
            }
            else
            {
                // A fragment still in progress here lost its last part.
                _fragmentLength = endsWithFragment ? 0 : -1;
                if (endsWithFragment)
                {
                    AppendFragment(element);
                }
                else
                {
                    AppendObu(element);
                }
            }

            first = false;
        }

        if (elements.Malformed)
        {
            _fragmentLength = -1;
        }
    }

    // Writes one OBU element with its size field set, after the temporal delimiter that opens the unit.
    private void AppendObu(ReadOnlySpan<byte> element)
    {
        if (element.IsEmpty)
        {
            return;
        }

        int headerSize = (element[0] & 0x04) != 0 ? 2 : 1;
        if (element.Length < headerSize)
        {
            return;
        }

        if (_length == 0)
        {
            Append([(Obu.TemporalDelimiter << 3) | 0x02, 0x00]);
        }

        ReadOnlySpan<byte> body = element[headerSize..];
        Span<byte> prefix = stackalloc byte[2 + Leb128.MaxSize];
        prefix[0] = (byte)(element[0] | 0x02);
        if (headerSize == 2)
        {
            prefix[1] = element[1];
        }

        int prefixSize = headerSize + Leb128.Write((uint)body.Length, prefix[headerSize..]);
        Append(prefix[..prefixSize]);
        Append(body);
    }

    private void Append(ReadOnlySpan<byte> data) => Grow(ref _temporalUnit, ref _length, data);

    private void AppendFragment(ReadOnlySpan<byte> data) =>
        Grow(ref _fragment, ref _fragmentLength, data);
}
