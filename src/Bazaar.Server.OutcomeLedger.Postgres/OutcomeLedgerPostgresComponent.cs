using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OutcomeLedger.Postgres;

/// <summary>
/// The Postgres provider of the outcome ledger module. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
/// </summary>
public sealed class OutcomeLedgerPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "outcome-ledger-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["outcome-ledger"],
        Provides: ["feature:outcome-ledger-postgres"],
        Description: "Postgres provider for the outcome ledger, whose services the host composes.",
        Tags: ["audit", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
