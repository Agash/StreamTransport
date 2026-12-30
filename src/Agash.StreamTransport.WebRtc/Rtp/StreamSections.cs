using System.Collections.Concurrent;
using System.Collections.Frozen;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Streams and their media sections under BUNDLE (RFC 9143 sections 9.2 and 15). Each local stream names its
/// section with the MID header extension until the peer's reports show it was received, and with an SDES MID
/// item in every report. Each received stream is associated with a section by the MID it carries, then by its
/// SSRC, then by a payload type only one section uses; a stream that fits no section is not decoded.
/// </summary>
/// <param name="streams">This side's streams.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class StreamSections(LocalStreams streams, ILogger logger)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<uint, Binding> _bindings = [];
    private readonly HashSet<uint> _undecodable = [];
    private readonly ConcurrentDictionary<uint, byte> _reported = new();
    private Tables _tables = Tables.Empty;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement)
    {
        var tables = Tables.From(agreement, streams);
        lock (_gate)
        {
            Volatile.Write(ref _tables, tables);

            // The SSRCs the peer signalled for each section.
            foreach (SdpMediaDescription remote in agreement.Remote.Media)
            {
                foreach (uint? ssrc in (uint?[])[remote.Ssrc, remote.RtxSsrc, remote.FecSsrc])
                {
                    if (ssrc is { } signalled)
                    {
                        _ = _bindings.TryAdd(signalled, new Binding(remote.Mid, Sequence: null));
                    }
                }
            }
        }
    }

    /// <summary>Follows a stream of this side's to another SSRC.</summary>
    public void OnLocalSsrcChanged()
    {
        lock (_gate)
        {
            Volatile.Write(ref _tables, Tables.From(_tables.Agreement, streams));
        }
    }

    /// <summary>The section a received packet's stream belongs to (RFC 9143 section 9.2).</summary>
    /// <param name="header">The packet's header.</param>
    /// <returns>The section's identification tag; null when the stream fits none.</returns>
    public string? Associate(in RtpHeader header)
    {
        Tables tables = Volatile.Read(ref _tables);
        lock (_gate)
        {
            _ = _bindings.TryGetValue(header.Ssrc, out Binding? known);
            if (header.Extensions.Mid is { } carried)
            {
                if (!tables.Mids.TryGetValue(carried, out string? named))
                {
                    return NoteUndecodable(header.Ssrc, "its MID names no section");
                }

                // A MID updates the stream's section only from a packet newer than the last update
                // (RFC 7941 section 4.2.6).
                if (
                    known is null
                    || known.Sequence is not { } last
                    || (short)(header.SequenceNumber - last) > 0
                )
                {
                    known = new Binding(named, header.SequenceNumber);
                    _bindings[header.Ssrc] = known;
                }
            }

            if (known is not null)
            {
                return
                    tables.PayloadTypes.TryGetValue(known.Mid, out FrozenSet<byte>? types)
                    && types.Contains(header.PayloadType)
                    ? known.Mid
                    : NoteUndecodable(header.Ssrc, "its payload type is not its section's");
            }

            if (tables.ByPayloadType.TryGetValue(header.PayloadType, out string? section))
            {
                _bindings[header.Ssrc] = new Binding(section, Sequence: null);
                return section;
            }

            return NoteUndecodable(header.Ssrc, "no MID, SSRC or payload type places it");
        }
    }

    /// <summary>
    /// The SSRC feedback about a stream goes out from: the local one of the section that receives it (RFC 8108
    /// section 5.2). A stream this side cannot place, or a section without a local SSRC, takes the session's.
    /// </summary>
    /// <param name="mediaSsrc">The peer's stream.</param>
    /// <returns>The SSRC.</returns>
    public uint FeedbackSource(uint mediaSsrc)
    {
        Binding? binding;
        lock (_gate)
        {
            _ = _bindings.TryGetValue(mediaSsrc, out binding);
        }

        return
            binding is not null
            && Volatile.Read(ref _tables).LocalSsrcs.TryGetValue(binding.Mid, out uint local)
            ? local
            : streams.ReportingSsrc;
    }

    /// <summary>Adds the MID to a packet of a stream no report from the peer covers yet (section 15.2).</summary>
    /// <param name="setupSsrc">The SSRC the stream was set up with.</param>
    /// <param name="extensions">The packet's extension values.</param>
    /// <returns>The values with the MID where it is due.</returns>
    public RtpExtensionValues WithMid(uint setupSsrc, RtpExtensionValues extensions)
    {
        Tables tables = Volatile.Read(ref _tables);
        uint wire = streams.WireSsrc(setupSsrc);
        return
            tables.Agreement.Extensions.Mid != 0
            && !_reported.ContainsKey(wire)
            && tables.LocalMids.TryGetValue(wire, out RtpMid mid)
            ? extensions with
            {
                Mid = mid,
            }
            : extensions;
    }

    /// <summary>Notes a reception report about one of this side's streams: the peer has it, MID and all.</summary>
    /// <param name="ssrc">The stream, as it goes out.</param>
    public void OnReported(uint ssrc) => _reported.TryAdd(ssrc, 0);

    /// <summary>The SDES chunk for a local source, with its section's MID (section 15.1).</summary>
    /// <param name="ssrc">The source, as it goes out.</param>
    /// <returns>The chunk.</returns>
    public SdesSource Describe(uint ssrc) =>
        new(
            ssrc,
            Volatile.Read(ref _tables).LocalMids.TryGetValue(ssrc, out RtpMid mid) ? mid : default
        );

    [LoggerMessage(
        EventId = 1189,
        Level = LogLevel.Information,
        Message = "RTP stream {Ssrc} is not decoded: {Reason} (RFC 9143 section 9.2)"
    )]
    private static partial void LogNotDecoded(ILogger logger, uint ssrc, string reason);

    private string? NoteUndecodable(uint ssrc, string reason)
    {
        if (_undecodable.Add(ssrc))
        {
            LogNotDecoded(logger, ssrc, reason);
        }

        return null;
    }

    // A stream's section, and the sequence number of the packet whose MID set it (null when the SSRC or a
    // payload type set it).
    private sealed record Binding(string Mid, ushort? Sequence);

    // What the accepted sections give: MID, payload type and local SSRC to section and back.
    private sealed record Tables(
        SessionAgreement Agreement,
        FrozenDictionary<RtpMid, string> Mids,
        FrozenDictionary<string, FrozenSet<byte>> PayloadTypes,
        FrozenDictionary<byte, string> ByPayloadType,
        FrozenDictionary<uint, RtpMid> LocalMids,
        FrozenDictionary<string, uint> LocalSsrcs
    )
    {
        public static Tables Empty { get; } = new(SessionAgreement.None, [], [], [], [], []);

        public static Tables From(SessionAgreement agreement, LocalStreams streams)
        {
            Dictionary<RtpMid, string> mids = [];
            Dictionary<string, FrozenSet<byte>> payloadTypes = [with(StringComparer.Ordinal)];
            Dictionary<uint, RtpMid> localMids = [];
            Dictionary<string, uint> localSsrcs = [with(StringComparer.Ordinal)];
            foreach (NegotiatedMediaInfo section in agreement.Media)
            {
                payloadTypes[section.Mid] =
                [
                    .. section.Codecs.Select(static c => (byte)c.PayloadType),
                    .. section.RemoteCodecs.Select(static c => (byte)c.PayloadType),
                ];
                bool tagged = RtpMid.TryCreate(section.Mid, out RtpMid tag) && tag.Length > 0;
                if (tagged)
                {
                    mids[tag] = section.Mid;
                }

                if (streams.LineFor(section.Mid, section.Kind) is not { } line)
                {
                    continue;
                }

                if (line.LocalSsrc != 0)
                {
                    localSsrcs[section.Mid] = streams.WireSsrc(line.LocalSsrc);
                }

                foreach (uint? ssrc in (uint?[])[line.LocalSsrc, line.RtxSsrc, line.FecSsrc])
                {
                    if (tagged && ssrc is { } local and not 0)
                    {
                        localMids[streams.WireSsrc(local)] = tag;
                    }
                }
            }

            // A payload type more than one section receives says nothing about the section (section 9.2).
            return new Tables(
                agreement,
                mids.ToFrozenDictionary(),
                payloadTypes.ToFrozenDictionary(StringComparer.Ordinal),
                payloadTypes
                    .SelectMany(static p => p.Value.Select(type => (Type: type, Mid: p.Key)))
                    .GroupBy(static p => p.Type)
                    .Where(static g => g.Count() == 1)
                    .ToFrozenDictionary(static g => g.Key, static g => g.First().Mid),
                localMids.ToFrozenDictionary(),
                localSsrcs.ToFrozenDictionary(StringComparer.Ordinal)
            );
        }
    }
}
