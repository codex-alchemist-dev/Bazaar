using Bazaar.Server.Git;
using Cdax.Setup;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Setup.Vault;

/// <summary>Registers the default Vault setup step.</summary>
public static class DefaultVaultServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="DefaultVaultStep"/> as an <see cref="ISetupStep"/>. <paramref name="dataRoot"/> returns the host data root and
    /// <paramref name="setting"/> reads a configuration key from the host (or the process variables for the CLI). The git module is optional.
    /// </summary>
    public static IServiceCollection AddBazaarSetupDefaultVault(this IServiceCollection services, Func<IServiceProvider, string> dataRoot, Func<IServiceProvider, Func<string, string?>> setting)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(dataRoot);
        ArgumentNullException.ThrowIfNull(setting);
        services.AddSingleton<ISetupStep>(sp => new DefaultVaultStep(() => dataRoot(sp), setting(sp), sp.GetService<IGitProvider>()));
        return services;
    }
}
