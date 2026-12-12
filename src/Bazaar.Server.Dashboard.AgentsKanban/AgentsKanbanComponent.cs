using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Dashboard.AgentsKanban;

/// <summary>Adds the "Agents and Kanban" section to the start-screen dashboard (docs/design/02 and 28). Without a reader provider the section is left out.</summary>
public sealed class AgentsKanbanComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dashboard-agents-kanban",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["dashboard"],
        Provides: ["dashboard:section:agents-kanban"],
        Description: "Adds the agents-and-Kanban section (agents on shift and resting, cards per column, loop-guard trips) to the start-screen dashboard.",
        Tags: ["dashboard"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IDashboardSectionSource, AgentsKanbanSource>();
    }
}
