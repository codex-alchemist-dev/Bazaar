using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Http.RateLimiting;

/// <summary>Registration of the HTTP rate bucket. The host composes it; the HTTP surface resolves <see cref="IHttpRateLimiter"/>.</summary>
public static class HttpRateLimitingServiceCollectionExtensions
{
    /// <summary>Adds the validated options, the clock and the per-principal HTTP rate bucket.</summary>
    public static IServiceCollection AddBazaarHttpRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<HttpRateLimitOptions>()
            .Bind(configuration.GetSection(HttpRateLimitOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<HttpRateLimitOptions>, HttpRateLimitOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<HttpRateLimitOptions>>().Value);
        services.TryAddSingleton<IHttpRateLimiter, HttpRateLimiter>();
        return services;
    }
}
