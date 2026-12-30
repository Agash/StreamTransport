using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>What every WebRTC transport of a host shares.</summary>
/// <param name="Connections">Makes peer connections.</param>
/// <param name="PayloadFormats">The registered RTP payload formats.</param>
/// <param name="Loggers">The logging.</param>
/// <param name="Mobility">Re-probes connections when the host's networks change; null for none.</param>
internal sealed record WebRtcTransportServices(
    PeerConnectionFactory Connections,
    RtpPayloadFormatRegistry PayloadFormats,
    ILoggerFactory Loggers,
    MobilityEngine? Mobility
);
