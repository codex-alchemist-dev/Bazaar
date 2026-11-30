using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OutcomeLedger;

/// <summary>
/// The outcome ledger module. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
/// </summary>
public sealed class OutcomeLedgerComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "outcome-ledger",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:outcome-ledger"],
        Description: "Records hard outcomes of agent work, such as CI results, reverts and owner accept or reject decisions, for reputation.",
        Tags: ["agents", "audit"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
