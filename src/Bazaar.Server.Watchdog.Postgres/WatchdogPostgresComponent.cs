using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Watchdog.Postgres;

/// <summary>
/// The Postgres provider of the watchdog (doc 75 section 5.10): the durable event history, the versions seen and the boot reports,
/// over the <c>watchdog</c> migration namespace that the <c>watchdog</c> component owns. Kicks are never written. It declares identity
/// and edges only; the stores are registered by <see cref="WatchdogPostgresServiceCollectionExtensions"/>. Optional and off by default.
/// </summary>
public sealed class WatchdogPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "watchdog-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["watchdog"],
        Provides: ["watchdog:store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for the watchdog: keeps silence and recovery events, the versions seen and boot reports in PostgreSQL.",
        Tags: ["health", "watchdog", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
