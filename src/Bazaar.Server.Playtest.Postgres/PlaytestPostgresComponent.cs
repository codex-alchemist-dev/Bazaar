using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Playtest.Postgres;

/// <summary>
/// The Playtest Postgres provider (kind Provider). Its AddServices binds the Postgres run store, replacing the fail-closed default, so the
/// host composes the store through this component. The <c>playtest</c> SQL is embedded in this project.
/// </summary>
public sealed class PlaytestPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "playtest-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["playtest"],
        Provides: ["feature:playtest-postgres"],
        Description: "Postgres run store for Playtest Mode, which replaces the fail-closed default store.",
        Tags: ["agents", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarPlaytestPostgres();
    }
}
