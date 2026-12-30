using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Turn;
using Microsoft.Extensions.Logging;
using WebRtcIceCandidate = Agash.StreamTransport.WebRtc.Ice.IceCandidate;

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
