using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.OfflineSync.Rules;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OfflineSync.Kanban;

/// <summary>
/// Supplies the Kanban transition checker to offline sync (docs/design/56-offline-sync-module.md section 5 item 3). Soft on both ends:
/// without Kanban's task store the checker is absent and Kanban field writes report ModuleUnavailable.
/// </summary>
public sealed class OfflineSyncKanbanComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "offline-sync-kanban",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["offline-sync:transitions:kanban"],
        SoftDependsOn: ["offline-sync", "kanban"],
        Description: "Checks Kanban status moves made offline against the transition table before offline sync merges them.",
        Tags: ["data", "company"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        // Null (and reported as degraded) when Kanban's task store is not registered, so the Kanban field rule is simply absent.
        services.TryAddSingletonOrNull<ITransitionChecker>(
            ManifestDefinition.Id,
            "transitions",
            [typeof(IKanbanTaskStore)],
            sp => new KanbanTransitionChecker(sp.GetRequiredService<IKanbanTaskStore>()));
    }
}
