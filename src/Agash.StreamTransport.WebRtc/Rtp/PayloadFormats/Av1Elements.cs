using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// The OBU elements of an AV1 RTP payload: each behind its LEB128 length, except the last when the
/// aggregation header's W field counts the elements. Enumeration stops at a length past the end.
/// </summary>
/// <param name="payload">The payload, aggregation header included.</param>
internal readonly ref struct Av1Elements(ReadOnlySpan<byte> payload)
{
    private readonly ReadOnlySpan<byte> _payload = payload;

    public Enumerator GetEnumerator() => new(_payload);

    public ref struct Enumerator
    {
        private readonly int _count;
        private ReadOnlySpan<byte> _rest;
        private int _index;

        internal Enumerator(ReadOnlySpan<byte> payload)
        {
            _count = payload.IsEmpty ? 0 : (payload[0] >> 4) & 0x3;
            _rest = payload.IsEmpty ? [] : payload[1..];
        }

        public ReadOnlySpan<byte> Current { get; private set; }

        // Whether Current is the payload's last element.
        public readonly bool IsLast => _rest.IsEmpty;

        // Whether enumeration stopped at a length running past the end.
        public bool Malformed { get; private set; }

        public bool MoveNext()
        {
            if (_rest.IsEmpty)
            {
                return false;
            }

            if (_count != 0 && _index == _count - 1)
            {
                Current = _rest;
                _rest = [];
            }
            else if (
                Leb128.TryRead(_rest, out uint size, out int read)
                && size <= (uint)(_rest.Length - read)
            )
            {
                Current = _rest.Slice(read, (int)size);
                _rest = _rest[(read + (int)size)..];
            }
            else
            {
                Malformed = true;
                _rest = [];
                return false;
            }

            _index++;
            return true;
        }
    }
}
