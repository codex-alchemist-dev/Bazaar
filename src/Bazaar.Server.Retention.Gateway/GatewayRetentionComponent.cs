using Bazaar.Server.Modules.Health;
using Bazaar.Server.Retention;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Retention.Gateway;

/// <summary>
/// Gateway usage retention (doc 05, doc 48 section 9): contributes the <c>gw_usage</c> data inventory entry and names the retention
/// category. The period is the retention table row <c>Bazaar:Retention:gateway_usage</c> (default keep). The sweeper's store for
/// <c>gw_usage</c> is <c>GatewayUsageRetentionStore</c> in <c>Bazaar.Server.Retention.Gateway.Postgres</c>, registered by its
/// <c>AddBazaarGatewayRetentionPostgres</c> (the host calls it next to this component).
/// </summary>
public sealed class GatewayRetentionComponent : ICdaxModule
{
    /// <summary>The retention category id: <c>Bazaar:Retention:gateway_usage</c> and the data inventory entry.</summary>
    public const string CategoryId = "gateway_usage";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gateway-retention",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["retention"],
        Provides: ["retention:store:gateway_usage"],
        Description: "Retention for gateway usage records: contributes the usage data category to retention, with keep as the default.",
        Tags: ["ai-gateway", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IDataInventoryContributor, GatewayInventory>();
    }

    private sealed class GatewayInventory : IDataInventoryContributor
    {
        // Usage rows hold agent ids, token counts and model ids; no prompt or completion text and no person (doc 05).
        public IReadOnlyList<DataInventoryEntry> Entries { get; } =
        [
            new DataInventoryEntry(CategoryId, "gw_usage", [], "Model call accounting per agent (tokens, latency, status)", ContainsPersonalData: false),
        ];
    }
}
