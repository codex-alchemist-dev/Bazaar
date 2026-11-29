using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Search.Http;

/// <summary>Registration of the search route's options (doc 02 WP10).</summary>
public static class SearchHttpServiceCollectionExtensions
{
    /// <summary>
    /// Adds the search route's options from <c>Bazaar:Http</c>, validated at start. The host still registers the search service
    /// (<c>Bazaar.Search</c> with a provider module) and the GC read access the route resolves.
    /// </summary>
    public static IServiceCollection AddBazaarSearchHttp(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<SearchHttpOptions>()
            .Bind(configuration.GetSection(SearchHttpOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SearchHttpOptions>, SearchHttpOptionsValidator>());
        return services;
    }
}
