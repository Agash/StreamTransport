using System.Collections.Immutable;
using System.Globalization;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>The payload types of a media description: what each carries, its parameters and its feedback.</summary>
/// <param name="offered">The payload types of the <c>m=</c> line, in its order.</param>
internal sealed class SdpPayloadTypes(ImmutableArray<int> offered)
{
    // RFC 3551 section 6: payload types a description may list without an a=rtpmap.
    private static readonly Dictionary<
        int,
        (string Name, int Clock, int? Channels)
    > _staticPayloadTypes = new()
    {
        [0] = ("PCMU", 8000, 1),
        [3] = ("GSM", 8000, 1),
        [4] = ("G723", 8000, 1),
        [8] = ("PCMA", 8000, 1),
        [9] = ("G722", 8000, 1),
        [13] = ("CN", 8000, 1),
        [18] = ("G729", 8000, 1),
    };
    private readonly Dictionary<int, (string Name, int Clock, int? Channels)> _rtpmap = [];
    private readonly Dictionary<int, string> _fmtp = [];
    private readonly Dictionary<int, List<string>> _feedback = [];
    private readonly List<string> _wildcardFeedback = [];

    /// <summary>Gets a value indicating whether RFC 8888 feedback is asked for.</summary>
    public bool CongestionControlFeedback { get; private set; }

    /// <summary>Gets a value indicating whether transport-wide feedback is asked for.</summary>
    public bool TransportWideFeedback { get; private set; }

    public void ReadMapping(string value)
    {
        // <pt> <name>/<clock>[/<channels>]
        int space = value.IndexOf(' ', StringComparison.Ordinal);
        if (space <= 0 || !TryParse(value.AsSpan(0, space), out int pt))
        {
            return;
        }

        string[] codec = value[(space + 1)..].Split('/');
        if (codec.Length < 2 || !TryParse(codec[1], out int clock))
        {
            return;
        }

        int? channels = codec.Length >= 3 && TryParse(codec[2], out int ch) ? ch : null;
        _rtpmap[pt] = (codec[0], clock, channels);
    }

    public void ReadParameters(string value)
    {
        int space = value.IndexOf(' ', StringComparison.Ordinal);
        if (space > 0 && TryParse(value.AsSpan(0, space), out int pt))
        {
            _fmtp[pt] = value[(space + 1)..];
        }
    }

    // "a=rtcp-fb:<pt> <feedback>"; "*" applies to every payload type (RFC 4585 section 4.2).
    public void ReadFeedback(string value)
    {
        int space = value.IndexOf(' ', StringComparison.Ordinal);
        if (space > 0 && value[(space + 1)..] == "ack ccfb")
        {
            // RFC 8888 asks for the wildcard; a peer that lists it per payload type means the same.
            CongestionControlFeedback = true;
        }
        else if (space > 0 && value[(space + 1)..] == "transport-cc")
        {
            // Listed per payload type by browsers; it is one feedback stream for the whole transport.
            TransportWideFeedback = true;
        }
        else if (space == 1 && value[0] == '*')
        {
            _wildcardFeedback.Add(value[(space + 1)..]);
        }
        else if (space > 0 && TryParse(value.AsSpan(0, space), out int pt))
        {
            (_feedback.TryGetValue(pt, out List<string>? list) ? list : _feedback[pt] = []).Add(
                value[(space + 1)..]
            );
        }
    }

    /// <summary>The codecs, for each payload type that says which it is.</summary>
    /// <returns>The codecs, in the order of the <c>m=</c> line.</returns>
    public ImmutableArray<SdpCodec> ToCodecs()
    {
        ImmutableArray<SdpCodec>.Builder codecs = ImmutableArray.CreateBuilder<SdpCodec>(
            offered.Length
        );
        foreach (int pt in offered)
        {
            if (
                !_rtpmap.TryGetValue(pt, out (string Name, int Clock, int? Channels) map)
                && !_staticPayloadTypes.TryGetValue(pt, out map)
            )
            {
                continue;
            }

            codecs.Add(
                new SdpCodec(
                    pt,
                    map.Name,
                    map.Clock,
                    map.Channels,
                    _fmtp.GetValueOrDefault(pt),
                    [
                        .. _feedback.TryGetValue(pt, out List<string>? fb) ? fb : [],
                        .. _wildcardFeedback,
                    ]
                )
            );
        }

        return codecs.DrainToImmutable();
    }

    private static bool TryParse(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
