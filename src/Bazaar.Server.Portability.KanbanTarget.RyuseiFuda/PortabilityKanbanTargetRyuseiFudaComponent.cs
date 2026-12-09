using Bazaar.Server.Modules.Health;
using Bazaar.Server.Portability.KanbanTarget;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Portability.KanbanTarget.RyuseiFuda;

/// <summary>
/// Registers the production Kanban import store, which writes through the RyuseiFuda task service (doc 44 section 8.2).
/// The task service is resolved lazily, so this registration adds no start-up dependency.
/// </summary>
public sealed class PortabilityKanbanTargetRyuseiFudaComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-kanban-target-ryusei-fuda",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        // audit stays hard: every trigger change must be audited, so the scheduler fails closed without it (doc 38, doc 15). gc is soft:
        // the event listener resolves IGcWakeSource and attach pings use the GC log. Without gc the schedule, the tick and the owner
        // pause and resume still run, event and attach triggers are idle, and health shows ryusei:event-listener as degraded
        // (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        DependsOn: ["kanban", "audit"],
        SoftDependsOn: ["gc", "psych-ward"],
        Provides: ["portability-kanban-target:ryusei-fuda"],
        EnabledByDefault: false,
        Description: "Writes imported tasks into the Kanban board through the RyuseiFuda task service.",
        Tags: ["portability", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<IImportTaskStore>(sp =>
            new TaskServiceImportStore(sp.GetRequiredService<Bazaar.RyuseiFuda.Kanban.TaskService>()));
    }
}
