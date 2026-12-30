using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Agash.StreamTransport.Stun;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>Something the state machine reports: a gathered candidate or a new state.</summary>
/// <param name="Candidate">A local candidate to trickle, or null.</param>
/// <param name="State">The new connection state, when <paramref name="Candidate"/> is null.</param>
internal readonly record struct IceEvent(IceCandidate? Candidate, IceConnectionState State);
