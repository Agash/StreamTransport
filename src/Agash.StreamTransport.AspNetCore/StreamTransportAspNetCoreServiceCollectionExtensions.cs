using Agash.StreamTransport.AspNetCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Service registration lives in the namespace of IServiceCollection, as the framework's own does, so it
// is found without a using directive.
#pragma warning disable IDE0130
namespace Microsoft.Extensions.DependencyInjection;

#pragma warning restore IDE0130

/// <summary>Registers WHIP and WHEP hosting in an ASP.NET Core application.</summary>
public static class StreamTransportAspNetCoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers what <c>MapWhip</c> and <c>MapWhep</c> need: the sessions they keep for their resources,
    /// ended at shutdown. Media sessions themselves come from <c>AddStreamTransport()</c>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection, for further calls.</returns>
    public static IServiceCollection AddHttpMediaEndpoints(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<HttpMediaResources>();
        return services;
    }
}
