using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ResourceLedger.Postgres;

/// <summary>
/// The Postgres provider of the resource ledger (doc 74 sections 6.3 and 6.5): the durable ledger over <c>resource_pool</c> and
/// <c>resource_lease</c>, whose migrations the <c>resource-ledger</c> component owns. It carries one small table of its own
/// (<c>resource_lease_ttl</c>, namespace <c>resource_ledger_postgres</c>). It declares identity and edges only; the ledger is registered
/// by <see cref="ResourceLedgerPostgresServiceCollectionExtensions"/>. Optional and off by default.
/// </summary>
public sealed class ResourceLedgerPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "resource-ledger-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["resource-ledger"],
        Provides: ["resource-ledger:store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for the resource ledger: durable leases with fencing tokens and restart reconcile, so a restart never forgets a claim on VRAM or RAM.",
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
