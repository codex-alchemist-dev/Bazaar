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
    public static IServiceCollection AddConstitutionSeed(this IServiceCollection services, ConstitutionVaultOptions? options) =>
        services.AddConstitutionSeed(() => options);

    /// <summary>
    /// As <see cref="AddConstitutionSeed(IServiceCollection, ConstitutionVaultOptions?)"/>, but the options are read when the seed runs, not
    /// when the container is built. A step that runs earlier in the same apply (the default Vault, <c>vault.default</c>) may have just written them.
    /// </summary>
    public static IServiceCollection AddConstitutionSeed(this IServiceCollection services, Func<ConstitutionVaultOptions?> options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        // The Vault catch-up is registered by the host (AddVaultIndexCatchUp) before this step, so the step depends on the Vault contract only.
        // Without the git or vault module the constitution vault is "unconfigured", exactly as when no options are set.
        services.TryAddSingleton<IConstitutionVault>(sp =>
            sp.GetService<IGitProvider>() is { } git && sp.GetService<IVaultCatchUp>() is { } catchUp
                ? new DeferredConstitutionVault(options, git, catchUp)
                : new UnconfiguredConstitutionVault());
        services.AddSingleton<ConstitutionSeedStep>();
        services.AddSingleton<ISetupStep>(sp => sp.GetRequiredService<ConstitutionSeedStep>());
        return services;
    }
}
