using Bazaar.Server.Modules.Health;
using Bazaar.Server.OfflineSync.Rules;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OfflineSync;

/// <summary>
/// Offline sync as a Bazaar Component (docs/design/56-offline-sync-module.md section 2). The merge rules of the other modules are
/// optional: a missing dependency disables only the rule for its data class, so every dependency here is soft.
/// </summary>
public sealed class OfflineSyncComponent : ICdaxModule
{
    /// <summary>The manifest, available without an instance for tests.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: OfflineSyncModule.ComponentId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:offline-sync"],
        SoftDependsOn: ["gc", "kanban", "vault", "audit", "degradation"],
        Description: "Offline editing with merge rules, so changes made without a connection sync back and merge with GC, Kanban, Vault and audit data.",
        Tags: ["data", "devices"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, OfflineSyncModuleEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarOfflineSync();
        services.TryAddSingleton<ISafetyKeyPolicy>(_ => ConfiguredSafetyKeyPolicy.From(configuration));
        // The rules whose state another module supplies (doc 56 section 2): each is present only when its dependency is registered.
        services.AddOfflineMergeRuleSource(OfflineMergeRuleSources.VaultCommit);
        services.AddOfflineMergeRuleSource(OfflineMergeRuleSources.KanbanField);
        services.AddOfflineMergeRuleSource(OfflineMergeRuleSources.Preference);
        services.TryAddSingleton<OfflineSyncBatchHandler>();
    }
}
