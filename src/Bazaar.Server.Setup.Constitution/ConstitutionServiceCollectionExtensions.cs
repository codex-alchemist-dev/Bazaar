using Bazaar.Server.Git;
using Bazaar.Server.Vault.Index;
using Cdax.Setup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Setup.Constitution;

/// <summary>Registers the Constitution seed step and the Vault adapter behind it.</summary>
public static class ConstitutionServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="ConstitutionSeedStep"/> as an <see cref="ISetupStep"/>. Needs an <see cref="IVaultCatchUp"/> (the host registers it with AddVaultIndexCatchUp) and an <c>IGitProvider</c>. With
    /// <paramref name="options"/> null the step is still registered and fails with a message naming the missing settings.
    /// Services use TryAdd, so a host's own Vault registrations win. Nothing is resolved here.
    /// </summary>
    public static IServiceCollection AddConstitutionSeed(this IServiceCollection services, ConstitutionVaultOptions? options)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The Vault catch-up is registered by the host (AddVaultIndexCatchUp) before this step, so the step depends on the Vault contract only.
        services.TryAddSingleton<IConstitutionVault>(sp => options is null
            ? new UnconfiguredConstitutionVault()
            : new GitConstitutionVault(options, sp.GetRequiredService<IGitProvider>(), sp.GetRequiredService<IVaultCatchUp>()));
        services.AddSingleton<ConstitutionSeedStep>();
        services.AddSingleton<ISetupStep>(sp => sp.GetRequiredService<ConstitutionSeedStep>());
        return services;
    }
}
