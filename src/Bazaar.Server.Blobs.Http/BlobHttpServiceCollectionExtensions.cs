using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Blobs.Http;

/// <summary>Registration of the blob routes' settings (doc 02 WP10).</summary>
public static class BlobHttpServiceCollectionExtensions
{
    /// <summary>
    /// Binds and validates <see cref="BlobHttpOptions"/> from <c>Bazaar:Http</c> and registers it as a singleton value. The host calls it
    /// next to <c>AddBazaarBlobs</c>; the routes are mapped by <see cref="BlobEndpoints.MapBazaarBlobRoutes"/>.
    /// </summary>
    public static IServiceCollection AddBazaarBlobHttp(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<BlobHttpOptions>()
            .Bind(configuration.GetSection(BlobHttpOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<BlobHttpOptions>, BlobHttpOptionsValidator>());
        services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<BlobHttpOptions>>().Value);
        return services;
    }
}
