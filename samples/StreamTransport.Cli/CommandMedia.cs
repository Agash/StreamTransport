using Microsoft.Extensions.DependencyInjection;
#if MACOS
using Agash.StreamTransport.MacOS;
#endif

namespace StreamTransport.Cli;

/// <summary>The media every command uses: sessions, codecs and the platform's inputs and outputs.</summary>
internal static class CommandMedia
{
    /// <summary>Registers it.</summary>
    /// <param name="services">The command's services.</param>
    /// <param name="maxBitrate">The most congestion control sends, in bits per second; null for its default.</param>
    public static void AddMedia(IServiceCollection services, long? maxBitrate)
    {
        services
            .AddStreamTransport()
            .AddStreamTransportWebRtc(configureCongestionControl: scream =>
            {
                if (maxBitrate is { } most)
                {
                    scream.MaxBitrateBps = most;
                }
            })
            .AddFFmpegCodecs()
            .AddOpusCodecs();
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            services.AddWindowsMedia();
        }
        else if (OperatingSystem.IsLinux())
        {
            services.AddLinuxMedia();
        }
#if MACOS
        services.AddMacOSMedia();
#endif
    }
}
