using Agash.StreamTransport;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Sessions;
using Agash.StreamTransport.TestSignal;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Service registration lives in the namespace of IServiceCollection, as the framework's own does, so it
// is found without a using directive.
#pragma warning disable IDE0130
namespace Microsoft.Extensions.DependencyInjection;

#pragma warning restore IDE0130

/// <summary>DI registration for StreamTransport media sessions.</summary>
public static class StreamTransportServiceCollectionExtensions
{
    /// <summary>
    /// Registers media sessions: the codec registry built from every registered encoder, decoder and
    /// processor factory, the devices, the test signal, the system <see cref="TimeProvider"/> unless one is
    /// registered, and the <see cref="IMediaSessionFactory"/>. What sessions run over is an
    /// <see cref="IMediaTransportFactory"/>, such as <c>AddStreamTransportWebRtc()</c>'s. Codecs come from
    /// their own packages' registrations, such as <c>AddFFmpegCodecs()</c> and <c>AddOpusCodecs()</c>, or from
    /// the host's own factories.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection, for further calls.</returns>
    public static IServiceCollection AddStreamTransport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The registry, devices and sessions log through ILogger<T>, which logging registers; it keeps a
        // logger factory the host registered already, as AddHttpClient does.
        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<MediaCodecRegistry>();
        services.TryAddSingleton<MediaDevices>();
        services.TryAddSingleton<TestSignalGenerator>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IVideoInputProvider, TestSignalVideoInputProvider>()
        );
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IAudioInputProvider, TestSignalAudioInputProvider>()
        );
        services.TryAddSingleton<IMediaSessionFactory, MediaSessionFactory>();
        return services;
    }
}
