using System.Buffers;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// The NAL units of an aggregation packet body: each a 16-bit big-endian size and the unit. Enumeration
/// stops at an empty unit or one whose size runs past the end.
/// </summary>
/// <param name="body">The packet after its aggregation header.</param>
internal readonly ref struct AggregatedNalUnits(ReadOnlySpan<byte> body)
{
    private readonly ReadOnlySpan<byte> _body = body;

    public Enumerator GetEnumerator() => new(_body);

    public ref struct Enumerator(ReadOnlySpan<byte> body)
    {
        private ReadOnlySpan<byte> _rest = body;

        public ReadOnlySpan<byte> Current { get; private set; }

        public bool MoveNext()
        {
            if (_rest.Length < 2)
            {
                return false;
            }

            int size = (_rest[0] << 8) | _rest[1];
            if (size == 0 || size > _rest.Length - 2)
            {
                _rest = [];
                return false;
            }

            Current = _rest.Slice(2, size);
            _rest = _rest[(2 + size)..];
            return true;
        }
    }
}
