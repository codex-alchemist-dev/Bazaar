using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OutcomeLedger.Postgres;

/// <summary>
/// The Postgres provider of the outcome ledger module. Registers its services itself, so the host holds no registration for it.
/// </summary>
public sealed class OutcomeLedgerPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "outcome-ledger-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["outcome-ledger"],
        Provides: ["feature:outcome-ledger-postgres", "outcome-ledger:reader"],
        Description: "Postgres provider for the outcome ledger.",
        Tags: ["audit", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOutcomeLedgerPostgres();
    }
}
