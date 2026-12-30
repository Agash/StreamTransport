using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Codecs.FFmpeg;
using Agash.StreamTransport.Codecs.Opus;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Tests;

// The container a host builds: sessions over WebRTC with the FFmpeg and Opus codecs.
internal static class MediaServices
{
    public static ServiceProvider Create(
        ILoggerFactory? loggers = null,
        IMeterFactory? meters = null
    )
    {
        ServiceCollection services = new();
        if (loggers is not null)
        {
            services.AddSingleton(loggers);
        }

        if (meters is not null)
        {
            services.AddSingleton(meters);
        }

        services.AddStreamTransport().AddStreamTransportWebRtc().AddFFmpegCodecs().AddOpusCodecs();
        return services.BuildServiceProvider();
    }

    // Both peers on one host connect over loopback.
    public static MediaSessionOptions Loopback(MediaSessionOptions options) =>
        options with
        {
            Transport = new WebRtcTransportOptions { IncludeLoopbackCandidates = true },
        };
}
