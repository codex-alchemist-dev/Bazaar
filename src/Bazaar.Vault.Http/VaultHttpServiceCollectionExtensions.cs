using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Vault.Http;

/// <summary>Registration of the Vault HTTP routes' settings.</summary>
public static class VaultHttpServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="VaultHttpOptions"/> from <c>Bazaar:Http</c> and validates it on start. The routes resolve the search
    /// service and the caller factory per request, so a missing one answers 503.
    /// </summary>
    public static IServiceCollection AddBazaarVaultHttp(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<VaultHttpOptions>()
            .Bind(configuration.GetSection(VaultHttpOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<VaultHttpOptions>, VaultHttpOptionsValidator>());
        services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<VaultHttpOptions>>().Value);
        return services;
    }
}
