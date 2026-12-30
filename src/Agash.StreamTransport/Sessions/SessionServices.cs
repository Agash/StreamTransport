using System.Collections.Immutable;
using System.Diagnostics;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Streams;
using Agash.StreamTransport.Sync;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Sessions;

/// <summary>What every media session of a host shares.</summary>
/// <param name="Codecs">The registered codecs and processors.</param>
/// <param name="Transports">Makes each session's transport.</param>
/// <param name="Clock">The media clock.</param>
/// <param name="Loggers">The logging.</param>
/// <param name="Metrics">The library's instruments.</param>
internal sealed record SessionServices(
    MediaCodecRegistry Codecs,
    IMediaTransportFactory Transports,
    MediaClock Clock,
    ILoggerFactory Loggers,
    StreamTransportMetrics Metrics
);
