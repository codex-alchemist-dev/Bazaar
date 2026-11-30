using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Projects;
using Bazaar.Server.Twin;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Twin.Kanban;

/// <summary>
/// The Kanban adapter of the Digital Twin (doc 25, "Digital Twin"): follows the Kanban task service and signals the Twin
/// (<see cref="TwinChangeKind.KanbanEdited"/>) when a project's board changes. Every end is soft: without Kanban nothing calls it,
/// and without Projects or the Twin it does nothing.
/// </summary>
public sealed class TwinKanbanComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "twin-kanban",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["twin:source:kanban"],
        SoftDependsOn: ["twin", "kanban", "projects"],
        Description: "Signals the Digital Twin when a project's Kanban board changes, so its roadmap facts are rebuilt after a debounce.",
        Tags: ["company", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddDegradationNeed(ManifestDefinition.Id, "observer", typeof(IProjectStore), typeof(ITwinChangeSignal));
        services.AddSingleton<IKanbanChangeObserver>(sp => new KanbanTwinChangeObserver(
            () => sp.GetService<IProjectStore>(),
            () => sp.GetService<ITwinChangeSignal>()));
    }
}
