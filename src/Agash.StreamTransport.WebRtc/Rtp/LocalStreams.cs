using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// The streams this side sends: the configured lines, and the SSRC each of their streams goes out under. A
/// stream keeps the SSRC it was set up with as its identity; after a collision (RFC 3550 section 8.2) another
/// one replaces it on the wire, and what the peer says about that one is mapped back.
/// </summary>
internal sealed class LocalStreams
{
    private readonly Lock _gate = new();

    // Each SSRC left behind, with the one its stream was set up with.
    private readonly Dictionary<uint, uint> _retired = [];
    private FrozenDictionary<uint, uint> _wire = [];
    private FrozenDictionary<uint, uint> _setup = [];
    private uint _reportingSsrc;

    public LocalStreams(ImmutableArray<MediaLine> lines)
    {
        Lines = lines;
        AudioSsrcs = lines
            .Where(static l => l.Kind == SdpMediaKind.Audio)
            .Select(static l => l.LocalSsrc)
            .ToFrozenSet();

        // A receive-only endpoint still reports, under an SSRC of its own.
        uint first = lines.Select(static l => l.LocalSsrc).FirstOrDefault(static s => s != 0);
        _reportingSsrc = first != 0 ? first : SecureRandom.Ssrc();
    }

    /// <summary>Gets the configured lines.</summary>
    public ImmutableArray<MediaLine> Lines { get; }

    /// <summary>Gets the audio streams, by the SSRC they were set up with.</summary>
    public FrozenSet<uint> AudioSsrcs { get; }

    /// <summary>Gets the SSRC this side reports from.</summary>
    public uint ReportingSsrc => Volatile.Read(ref _reportingSsrc);

    /// <summary>
    /// The line a section runs on: the same identification tag and kind, else the same kind. A peer's offer
    /// numbers its sections its own way (a browser may put video first), so the kind decides.
    /// </summary>
    /// <param name="mid">The section's identification tag.</param>
    /// <param name="kind">The section's kind.</param>
    /// <returns>The line; null when this side has none of the kind.</returns>
    public MediaLine? LineFor(string mid, SdpMediaKind kind) =>
        Lines.FirstOrDefault(l => l.Mid == mid && l.Kind == kind)
        ?? Lines.FirstOrDefault(l => l.Kind == kind);

    /// <summary>The SSRC a stream goes out under.</summary>
    /// <param name="setup">The SSRC it was set up with.</param>
    /// <returns>The SSRC on the wire.</returns>
    public uint WireSsrc(uint setup) =>
        Volatile.Read(ref _wire).TryGetValue(setup, out uint wire) ? wire : setup;

    /// <summary>The SSRC a stream was set up with.</summary>
    /// <param name="wire">The SSRC it goes out under.</param>
    /// <returns>The SSRC it was set up with.</returns>
    public uint SetupSsrc(uint wire) =>
        Volatile.Read(ref _setup).TryGetValue(wire, out uint setup) ? setup : wire;

    /// <summary>Whether this side sends or reports from an SSRC, as it goes out.</summary>
    /// <param name="wire">The SSRC on the wire.</param>
    /// <returns>Whether it is one of this side's.</returns>
    public bool Uses(uint wire)
    {
        if (wire == ReportingSsrc)
        {
            return true;
        }

        foreach (MediaLine line in Lines)
        {
            if (
                (line.LocalSsrc != 0 && WireSsrc(line.LocalSsrc) == wire)
                || (line.RtxSsrc is { } rtx && WireSsrc(rtx) == wire)
                || (line.FecSsrc is { } fec && WireSsrc(fec) == wire)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The SSRCs a description names as a stream's previous ones (RFC 5576 section 6.2).</summary>
    /// <param name="setup">The SSRC the stream was set up with.</param>
    /// <returns>The SSRCs it left behind.</returns>
    public ImmutableArray<uint> PreviousSsrcs(uint setup)
    {
        lock (_gate)
        {
            return [.. _retired.Where(p => p.Value == setup).Select(static p => p.Key)];
        }
    }

    /// <summary>Puts the SSRC a stream goes out under into a packet that leaves.</summary>
    /// <param name="rtp">The packet.</param>
    /// <param name="setup">The SSRC its stream was set up with, which it carries.</param>
    /// <returns>The SSRC on the wire.</returns>
    public uint Rewrite(Span<byte> rtp, uint setup)
    {
        uint wire = WireSsrc(setup);
        if (wire != setup)
        {
            BinaryPrimitives.WriteUInt32BigEndian(rtp[8..], wire);
        }

        return wire;
    }

    /// <summary>Moves a stream off a colliding SSRC to a new random one neither side has used.</summary>
    /// <param name="colliding">The SSRC, as it goes out.</param>
    /// <param name="isRemote">Whether the peer uses an SSRC.</param>
    /// <param name="replacement">The new SSRC.</param>
    /// <returns>False when this side does not use the colliding one.</returns>
    public bool TryReplace(uint colliding, Func<uint, bool> isRemote, out uint replacement)
    {
        lock (_gate)
        {
            replacement = 0;
            if (!Uses(colliding))
            {
                return false;
            }

            do
            {
                replacement = SecureRandom.Ssrc();
            } while (
                Uses(replacement) || _retired.ContainsKey(replacement) || isRemote(replacement)
            );

            uint setup = SetupSsrc(colliding);
            _retired[colliding] = setup;
            Dictionary<uint, uint> wire = new(_wire) { [setup] = replacement };
            Volatile.Write(ref _wire, wire.ToFrozenDictionary());
            Volatile.Write(
                ref _setup,
                wire.ToFrozenDictionary(static p => p.Value, static p => p.Key)
            );
            if (_reportingSsrc == colliding)
            {
                Volatile.Write(ref _reportingSsrc, replacement);
            }

            return true;
        }
    }
}
