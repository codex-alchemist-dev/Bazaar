using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Reputation.Postgres;

/// <summary>
/// The Postgres provider of the reputation module. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
/// </summary>
public sealed class ReputationPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reputation-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["reputation"],
        SoftDependsOn: ["psych-ward"],
        Provides: ["feature:reputation-postgres"],
        Description: "Postgres provider for reputation data, whose stores the host composes.",
        Tags: ["agents", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
