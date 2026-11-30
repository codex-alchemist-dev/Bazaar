using Bazaar.Server.Modules.Health;
using Bazaar.Server.Portability.KanbanTarget;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
        // The import store is an adapter over the Kanban task service, so it needs kanban.
        DependsOn: ["kanban"],
        Provides: ["portability-kanban-target:ryusei-fuda"],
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
