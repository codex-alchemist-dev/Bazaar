using Bazaar.Install.Trust;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Install.Postgres;

/// <summary>
/// The Postgres provider of the install module's publisher trust store. It registers <see cref="PostgresTrustedKeyStore"/> as the
/// <see cref="ITrustedKeyStore"/>. The registration is a plain add, not a try-add: the host registers an empty store as a
/// fallback, and this one must replace it, so the last registration wins and the host's fallback never serves lookups.
/// </summary>
public sealed class InstallPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "install-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:install-postgres"],
        Description: "Postgres provider for the module install feature, storing the trusted publisher keys in PostgreSQL.",
        Tags: ["data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>Registers the store. It needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.</summary>
    /// <exception cref="InvalidOperationException">Thrown at first resolve when the host registered no <c>NpgsqlDataSource</c>.</exception>
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarInstallPostgres();
    }
}

/// <summary>Registration of the durable publisher trust store. The host and the component both call it, so it is idempotent.</summary>
public static class InstallPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="PostgresTrustedKeyStore"/> as the <see cref="ITrustedKeyStore"/>, replacing any earlier store (the module host
    /// wiring's empty fallback store is only a try-add). Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarInstallPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new PostgresTrustedKeyStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetService<TimeProvider>(),
            audit: sp.GetService<ITransactionalAuditLog>()));
        services.Replace(ServiceDescriptor.Singleton<ITrustedKeyStore>(sp => sp.GetRequiredService<PostgresTrustedKeyStore>()));
        return services;
    }
}
