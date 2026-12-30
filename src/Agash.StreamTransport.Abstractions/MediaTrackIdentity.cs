using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// The track a peer sends on a section, as its <c>a=msid</c> names it (RFC 8830 section 2): the
/// MediaStream it belongs to and the track's own id. Tracks the peer puts in one MediaStream are played
/// out in sync (RFC 8830 section 1).
/// </summary>
/// <param name="StreamId">The MediaStream's id, or null for a track in none (<c>-</c>).</param>
/// <param name="TrackId">The track's id, or null when the peer gave none.</param>
public sealed record MediaTrackIdentity(string? StreamId, string? TrackId);
