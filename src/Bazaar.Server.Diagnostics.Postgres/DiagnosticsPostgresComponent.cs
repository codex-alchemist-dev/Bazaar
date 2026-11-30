using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Diagnostics.Postgres;

/// <summary>
/// The Postgres provider component of the diagnostics module. Binds the crash stores to Postgres. It needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// </summary>
public sealed class DiagnosticsPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "diagnostics-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["diagnostics-adapters"],
        Provides: ["provider:diagnostics-postgres"],
        Description: "Postgres provider for crash diagnostics, storing crash reports, installs and diagnoses.",
        Tags: ["observability", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarDiagnosticsPostgres();
    }
}
