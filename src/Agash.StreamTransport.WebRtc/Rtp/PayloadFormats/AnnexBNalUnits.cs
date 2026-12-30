using System.Buffers;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// The NAL units of an Annex-B byte stream, as ranges of their bytes without start codes or trailing zero
/// bytes. Enumerating allocates nothing.
/// </summary>
/// <param name="stream">The byte stream.</param>
/// <param name="startsWithNal">True when the stream opens with a NAL unit's first byte and no start code.</param>
internal readonly ref struct AnnexBNalUnits(ReadOnlySpan<byte> stream, bool startsWithNal = false)
{
    private readonly ReadOnlySpan<byte> _stream = stream;
    private readonly bool _startsWithNal = startsWithNal;

    public Enumerator GetEnumerator() => new(_stream, _startsWithNal);

    public ref struct Enumerator
    {
        private readonly ReadOnlySpan<byte> _stream;
        private int _next;

        internal Enumerator(ReadOnlySpan<byte> stream, bool startsWithNal)
        {
            _stream = stream;
            _next = startsWithNal ? 0 : NextStart(stream, 0);
        }

        public Range Current { get; private set; }

        public bool MoveNext()
        {
            if (_next < 0 || _next >= _stream.Length)
            {
                return false;
            }

            int start = _next;
            int following = NextStart(_stream, start);
            int end = following < 0 ? _stream.Length : following - 3;
            _next = following;

            // A NAL unit ends in its stop bit or cabac_zero_words (00 00 03), so zeros before the next
            // start code are the stream's own padding and the extra byte of a four-byte start code.
            while (end > start && _stream[end - 1] == 0)
            {
                end--;
            }

            Current = start..end;
            return true;
        }

        // The index just past the next 00 00 01 at or after from, or -1.
        private static int NextStart(ReadOnlySpan<byte> stream, int from)
        {
            ReadOnlySpan<byte> startCode = [0, 0, 1];
            int found = stream[from..].IndexOf(startCode);
            return found < 0 ? -1 : from + found + startCode.Length;
        }
    }
}
