using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Components.Backup.Postgres;

/// <summary>
/// The Postgres backup run log (<see cref="BackupPostgresServiceCollectionExtensions"/>) as a Bazaar Component. It is a provider: the host
/// composes it in HostApplicationExtensions after the backup feature, so this component declares the manifest and registers nothing itself.
/// </summary>
public sealed class BackupPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "backup-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["backup"],
        Provides: ["provider:backup-postgres"],
        Description: "Postgres store for the backup run log, the provider behind the backup feature.",
        Tags: ["backup", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
