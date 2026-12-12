using Bazaar.Server.Dashboard.AgentsKanban;
using Bazaar.Server.Dashboard.AwaitingYou;
using Bazaar.Server.Dashboard.WorkLoop;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Dashboard.Postgres;

/// <summary>Postgres readers for the awaiting-you, agents-and-Kanban and work-loop dashboard sections (docs/design/02, Since-last-seen dashboard). Needs an <c>NpgsqlDataSource</c> from the host; reads only, owns no tables.</summary>
public sealed class DashboardPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dashboard-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["dashboard-awaiting-you", "dashboard-agents-kanban", "dashboard-work-loop"],
        Provides: ["dashboard:awaiting-you-reader", "dashboard:agents-kanban-reader", "dashboard:work-loop-reader"],
        Description: "Postgres readers behind the awaiting-you, agents-and-Kanban and work-loop dashboard sections.",
        Tags: ["dashboard", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IAwaitingYouReader, PostgresAwaitingYouReader>();
        services.AddSingleton<IAgentsKanbanReader, PostgresAgentsKanbanReader>();
        services.AddSingleton<IWorkLoopReader, PostgresWorkLoopReader>();
    }
}
