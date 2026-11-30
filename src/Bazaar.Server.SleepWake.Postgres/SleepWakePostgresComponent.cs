using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SleepWake.Postgres;

/// <summary>
/// The Postgres provider of sleep/wake (doc 75 section 5.10): the durable wake schedules and the transition history, over the
/// <c>sleep_wake</c> migration namespace that the <c>sleep-wake</c> component owns. Live sleep state stays in memory. It declares
/// identity and edges only; the stores are registered by <see cref="SleepWakePostgresServiceCollectionExtensions"/>. Optional and off by default.
/// </summary>
public sealed class SleepWakePostgresComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sleep-wake-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sleep-wake"],
        Provides: ["sleep-wake:store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for sleep/wake: keeps wake schedules and the sleep and wake transition history in PostgreSQL so they survive a restart.",
        Tags: ["health", "sleep", "data", "provider"]);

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
