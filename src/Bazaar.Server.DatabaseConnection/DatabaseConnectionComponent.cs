using Bazaar.Components.ManagedPostgres;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.Hosting;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Secrets;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.DatabaseConnection;

/// <summary>
/// The host's connection to its database (doc 42 section 6.8, PROPOSED). Registers <see cref="IHostConnectionSource"/>: External resolves
/// the secret reference, Managed derives the connection from the bootstrapped cluster. Also registers the password store sealed under the
/// identity KEK, which wins over the machine-keyed store whenever a KEK exists. A kernel component: nothing starts without a database.
/// </summary>
public sealed class DatabaseConnectionComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "database-connection",
        Version: "0.1.0",
        Kind: ComponentKind.Kernel,
        DependsOn: ["managed-postgres", "secrets"],
        SoftDependsOn: ["identity-kek"],
        Provides: ["host:database-connection"],
        Description: "How the host reaches its database: the secret reference in External mode, the bootstrapped cluster with a KEK-sealed password in Managed mode.",
        Tags: ["data", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        if (BazaarHostOptionsValidator.IsManagedDatabase(configuration))
        {
            services.AddSingleton<IHostConnectionSource>(sp => new ManagedHostConnectionSource(sp.GetRequiredService<ManagedPostgresHostedService>()));
            AddSealedStore(services);
        }
        else
        {
            services.AddSingleton<IHostConnectionSource>(sp => new ExternalHostConnectionSource(
                sp.GetRequiredService<IOptions<BazaarHostOptions>>().Value.DatabaseConnectionReference,
                sp.GetRequiredService<ISecretResolver>()));
        }
    }

    /// <summary>Registers the KEK-sealed password store beside the machine-keyed one; <see cref="ManagedPasswordStores.Pick"/> chooses by priority.</summary>
    public static IServiceCollection AddSealedStore(IServiceCollection services)
    {
        services.AddSingleton<IManagedPasswordStore>(sp =>
        {
            var legacyPath = sp.GetRequiredService<IOptions<ManagedPostgresOptions>>().Value.ResolvedPasswordStorePath;
            return new KekSealedManagedPasswordStore(
                legacyPath + ".sealed",
                () => sp.GetService<IKekProvider>(),
                loadLegacy: async ct =>
                {
                    var older = sp.GetServices<IManagedPasswordStore>().Where(s => s is not KekSealedManagedPasswordStore && s.Priority >= 0).ToList();
                    foreach (var store in older)
                    {
                        if (await store.LoadAsync(ct) is { } password)
                        {
                            return password;
                        }
                    }

                    return null;
                },
                removeLegacy: () => File.Delete(legacyPath));
        });
        services.AddSingleton<IManagedRolePasswordStore>(sp => new KekSealedManagedRolePasswordStore(
            sp.GetRequiredService<IOptions<ManagedPostgresOptions>>().Value.ResolvedPasswordStorePath + ".application.sealed",
            () => sp.GetService<IKekProvider>()));
        return services;
    }
}
