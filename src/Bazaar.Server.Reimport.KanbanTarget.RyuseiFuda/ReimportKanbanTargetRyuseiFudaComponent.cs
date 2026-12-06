using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Reimport.KanbanTarget.RyuseiFuda;

/// <summary>
/// Binds the Kanban re-import target to the RyuseiFuda task service (doc 76 section 6.4). The task service is resolved lazily, so this
/// registration adds no start-up dependency.
/// </summary>
public sealed class ReimportKanbanTargetRyuseiFudaComponent : ICdaxModule
{
    /// <summary>The manifest. Optional and off by default.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reimport-kanban-target-ryusei-fuda",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["kanban", "reimport-kanban-target"],
        Provides: ["reimport-kanban-board:ryusei-fuda"],
        EnabledByDefault: false,
        Description: "Writes re-imported Kanban changes through the RyuseiFuda task service.",
        Tags: ["reimport", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IReimportOwnerCheck, FailClosedOwnerCheck>();
        services.Replace(ServiceDescriptor.Singleton<IKanbanReimportBoard>(sp =>
            new TaskServiceReimportBoard(sp.GetRequiredService<TaskService>(), sp.GetRequiredService<IReimportOwnerCheck>())));
    }
}
