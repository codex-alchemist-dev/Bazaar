using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OwnerRecovery.Postgres;

/// <summary>
/// The Postgres stores of owner recovery (doc 48 sections 7 and 7a) as a Bazaar Component: the case store, the backup-owner member
/// store and the owner device revoker. They need the host's <c>NpgsqlDataSource</c>. The id is <c>owner-recovery-postgres</c>, so the
/// migration namespace (the id with '-' replaced by '_') is <c>owner_recovery_postgres</c>, the folder under <c>Sql/components</c>.
/// </summary>
public sealed class OwnerRecoveryPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "owner-recovery-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["remote", "device-enrolment-postgres"],
        Provides: ["provider:owner-recovery-postgres"],
        Description: "Postgres stores for owner recovery: cases with their audit events, backup-owner credentials and quorum, and the owner device revoker.",
        Tags: ["identity", "recovery", "provider", "data"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarOwnerRecoveryPostgres();
    }
}
