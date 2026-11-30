using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ReviewLedger.Postgres;

/// <summary>
/// The Postgres provider of the review ledger module. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
/// </summary>
public sealed class ReviewLedgerPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "review-ledger-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["review-ledger"],
        Provides: ["feature:review-ledger-postgres"],
        Description: "Postgres provider for the review ledger, whose stores the host composes.",
        Tags: ["agents", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
