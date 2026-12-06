using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Alerts.Postgres;

/// <summary>
/// The Postgres provider for the Alert module (docs/design/96 section 3). It supplies the store behind <see cref="IAlertStore"/>. Switched
/// off, the Alert module stays loaded and reports the store as not wired (health) instead of failing; publishing is then a no-op.
/// </summary>
public sealed class AlertsPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "alerts-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["alerts"],
        Provides: ["alerts:store:postgres"],
        Description: "Postgres provider for the Alert module: the alert and alert event store.",
        Tags: ["alerts", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<NpgsqlDataSource>("data-source"),
            ModuleProbe.Resolves<IAlertStore>("alert-store"));
        services.AddBazaarAlertsPostgres();
    }
}
