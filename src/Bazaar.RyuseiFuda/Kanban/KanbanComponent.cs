using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Kanban.Health;
using Bazaar.RyuseiFuda.Kanban.Wire;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Health;
using Bazaar.Server.Jobs;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>
/// Kanban as a Bazaar Component (docs/design/12-kanban-and-dependencies.md, docs/design/BAZAAR-COMPONENTS.md). Registers the task
/// repositories and <see cref="TaskService"/>. It needs the shared <c>NpgsqlDataSource</c> from the kernel and depends on no other component.
/// </summary>
public sealed class KanbanComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "kanban",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:kanban"],
        // GC is optional: the task service records to the GC log only when it is present (doc 40, section 3).
        SoftDependsOn: ["gc"]);

    /// <summary>The policy entry for <c>kanban.transition</c> (doc 15, Enforcement).</summary>
    public static ToolCapability TransitionCapability { get; } = new(
        KanbanTransitionTool.ToolName,
        ToolTier.AutonomousWithNotice,
        CapabilityClass.Exec,
        SessionRoles.Actor,
        new RateRule(60, TimeSpan.FromHours(1)));

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<TaskRepository>();
        services.TryAddSingleton<TaskEdgeRepository>();
        services.TryAddSingleton<TaskEventRepository>();
        services.TryAddSingleton<TaskLinkRepository>();
        services.TryAddSingleton<TaskService>();
        services.TryAddSingleton<BoardDirectoryRepository>();
        services.TryAddSingleton<IBoardDirectoryReader>(sp => sp.GetRequiredService<BoardDirectoryRepository>());

        // Agent tool (doc 12, WP5). The turn path builds its tool registry from every ToolRegistration, so this is what makes
        // kanban.transition runnable. Policy (doc 15) fails closed without a capability: a board move is autonomous with a
        // notice from an actor session, hard taint escalates it to owner approval, and the quota caps a runaway agent. The
        // task service still applies its own guard to every call.
        services.TryAddSingleton<KanbanTransitionTool>();
        services.AddSingleton(sp => new ToolRegistration(KanbanTransitionTool.ToolName, sp.GetRequiredService<KanbanTransitionTool>()));
        services.AddSingleton(TransitionCapability);
        services.AddSingleton(KanbanTransitionTool.Definition);

        // The card a turn woken by an assignment shows the model (doc 12, Assignment wake). Without it that turn has no context.
        services.AddSingleton<Bazaar.Server.Agents.Turns.Context.IContextSource>(sp => new AssignmentContextSource(sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));

        services.AddSingleton<Bazaar.Server.Agents.Turns.ITurnReplyTarget>(sp => new AssignmentReplyTarget(sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));

        // Board read over the wire (doc 12, board view). Owner-only until project membership is decided (see BoardAccess.cs).
        services.TryAddSingleton<IBoardAccessPolicy, OwnerOnlyBoardAccess>();
        services.AddSingleton<IWireRequestHandler, BoardSnapshotHandler>();
        // Owner move (doc 12, Card revision and client move command): the authorised UI command, owner principal only.
        services.AddSingleton<IWireRequestHandler, BoardMoveHandler>();
        // Owner assign (doc 12, Assign authority and command [PROPOSED]): owner principal only.
        services.AddSingleton<IWireRequestHandler, BoardAssignHandler>();

        // Deadline scanner (doc 12, WP11): the job handler the poller runs for kanban.deadline_scan.
        var deadline = new DeadlineScanOptions();
        configuration.GetSection(DeadlineScanOptions.SectionName).Bind(deadline);
        services.TryAddSingleton(deadline);
        services.TryAddSingleton<TaskDeadlineRepository>();
        services.TryAddSingleton<DeadlineScanHandler>();
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<DeadlineScanHandler>());
        services.AddSingleton(new RecurringJob(DeadlineScanHandler.JobKind, deadline.Interval));

        // Project health feeder (doc 25): blocked share and reopened cards, one health project per board project.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthFactSource, KanbanHealthFactSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthProjectSource, KanbanHealthProjectSource>());
    }
}
