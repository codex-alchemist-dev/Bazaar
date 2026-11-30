using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.HardwareProbe.Postgres;

/// <summary>
/// The Postgres provider of the hardware probe (doc 74 section 6.5): the durable profile, drift and tier override store over the
/// <c>hardware_probe</c> migration namespace that <c>hardware-probe</c> owns. It declares identity and edges only; the store is
/// registered by <see cref="HardwareProbePostgresServiceCollectionExtensions"/>. Optional and off by default.
/// </summary>
public sealed class HardwareProbePostgresComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hardware-probe-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["hardware-probe"],
        Provides: ["hardware-probe:store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for the hardware probe: stores profiles, drift events and tier overrides in PostgreSQL so drift is seen across restarts.",
        Tags: ["hardware", "data", "provider"]);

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
