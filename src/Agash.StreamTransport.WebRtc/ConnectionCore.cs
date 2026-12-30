using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Srtp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc;

/// <summary>What the parts of a connection share.</summary>
/// <param name="Options">The connection's options.</param>
/// <param name="Clock">Its clock.</param>
/// <param name="Streams">The streams this side sends.</param>
/// <param name="Ice">The path.</param>
/// <param name="Secure">The keys.</param>
/// <param name="Metrics">The metrics.</param>
/// <param name="Logger">The connection's logger.</param>
/// <param name="Cname">
/// This side's canonical name, 96 random bits (RFC 7022 section 4.2), so it ties the streams together without
/// identifying it.
/// </param>
internal sealed record ConnectionCore(
    PeerConnectionOptions Options,
    ConnectionClock Clock,
    LocalStreams Streams,
    IceSession Ice,
    DtlsSrtpTransport Secure,
    WebRtcMetrics Metrics,
    ILogger Logger,
    string Cname
);
