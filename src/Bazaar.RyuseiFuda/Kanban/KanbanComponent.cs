using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Kanban.Health;
using Bazaar.RyuseiFuda.Kanban.Wire;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Health;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>
/// Kanban as a Bazaar Component (docs/design/12-kanban-and-dependencies.md, docs/design/BAZAAR-COMPONENTS.md). Registers
/// <see cref="TaskService"/>. The storage comes from a provider project (<c>Bazaar.RyuseiFuda.Postgres</c>) that registers the stores; this component depends on no other component.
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
        SoftDependsOn: ["gc"],
        Description: "Kanban dependency board: tasks move through Backlog, Ready, In progress, Review and Done, with automatic Blocked marking.",
        Tags: ["company", "data"]);

    /// <summary>The policy entry for <c>kanban.transition</c> (doc 15, Enforcement).</summary>
    public static ToolCapability TransitionCapability { get; } = new(
        KanbanTransitionTool.ToolName,
        ToolTier.AutonomousWithNotice,
        CapabilityClass.Exec,
        SessionRoles.Actor,
        new RateRule(60, TimeSpan.FromHours(1)));

    /// <summary>The policy entry for <c>kanban.add_criteria</c> (doc 15, Enforcement): writing the acceptance list of a task that has not started.</summary>
    public static ToolCapability AddCriteriaCapability { get; } = new(
        KanbanAddCriteriaTool.ToolName,
        ToolTier.AutonomousWithNotice,
        CapabilityClass.Exec,
        SessionRoles.Actor,
        new RateRule(30, TimeSpan.FromHours(1)));

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // The kanban.* settings (doc 12, Settings). The host composes them into its registry; the task service reads its own defaults.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, KanbanSettingContribution>());

        services.AddModuleHealth(Manifest);
        // The task service needs an IKanbanTaskStore, which the storage provider registers (Bazaar.RyuseiFuda.Postgres).
        // The per-project kanban settings the task service applies on each call (doc 12, Settings). Without a settings store, the shipped defaults.
        services.TryAddSingleton<ITaskPolicySource>(sp => sp.GetService<ISettingStore>() is { } store
            ? new SettingStoreTaskPolicySource(store)
            : new FixedTaskPolicySource(new TaskServiceOptions()));
        services.TryAddSingleton<TaskService>();
        // A person's gc.send can attach a card; the GC module asks this resolver for its snapshot (doc 01, snapshot resolvers).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Bazaar.Server.Gc.Refs.IEntryRefSnapshotResolver, TaskRefSnapshotResolver>());
        // The port agent task creation uses (doc 12, intake, PROPOSED); the intake module reaches the task service through it.
        services.TryAddSingleton<ITaskIntake>(sp => sp.GetRequiredService<TaskService>());
        services.TryAddSingleton<IAgentCardReader>(sp => sp.GetRequiredService<TaskService>());
        // The inbound port of the server verifier (doc 12, Acceptance contract, PROPOSED). It is a separate registration so only the
        // verification module receives it; the agent tool is built on TaskService.TransitionAsync and cannot set a pass.
        services.TryAddSingleton<IAcceptanceVerdictSink>(sp => sp.GetRequiredService<TaskService>());

        // Agent tool (doc 12, WP5). The turn path builds its tool registry from every ToolRegistration, so this is what makes
        // kanban.transition runnable. Policy (doc 15) fails closed without a capability: a board move is autonomous with a
        // notice from an actor session, hard taint escalates it to owner approval, and the quota caps a runaway agent. The
        // task service still applies its own guard to every call.
        services.TryAddSingleton<KanbanTransitionTool>();
        services.AddSingleton(sp => new ToolRegistration(KanbanTransitionTool.ToolName, sp.GetRequiredService<KanbanTransitionTool>()));
        services.AddSingleton(TransitionCapability);
        services.AddSingleton(KanbanTransitionTool.Definition);
        // Acceptance list (doc 12, Acceptance contract [PROPOSED]): the planner's tool. No tool sets a pass flag.
        services.TryAddSingleton<KanbanAddCriteriaTool>();
        services.AddSingleton(sp => new ToolRegistration(KanbanAddCriteriaTool.ToolName, sp.GetRequiredService<KanbanAddCriteriaTool>()));
        services.AddSingleton(AddCriteriaCapability);
        services.AddSingleton(KanbanAddCriteriaTool.Definition);

        // The assignment-wake context source and reply target (doc 12, Assignment wake) read the card from the database, so the storage
        // provider registers them (Bazaar.RyuseiFuda.Postgres).

        // Board read over the wire (doc 12, board view). Owner-only until project membership is decided (see BoardAccess.cs).
        services.TryAddSingleton<IBoardAccessPolicy, OwnerOnlyBoardAccess>();
        services.AddSingleton<IWireRequestHandler, BoardSnapshotHandler>();
        // Owner move (doc 12, Card revision and client move command): the authorised UI command, owner principal only.
        services.AddSingleton<IWireRequestHandler, BoardMoveHandler>();
        // Owner assign (doc 12, Assign authority and command [PROPOSED]): owner principal only.
        services.AddSingleton<IWireRequestHandler, BoardAssignHandler>();
        // Owner board commands (doc 12, Owner board commands [PROPOSED]): create or rename a board, pin a message as a card, change an edge.
        // Owner principal only. board.create needs IBoardDirectoryWriter, which the storage provider registers (Bazaar.RyuseiFuda.Postgres).
        services.AddSingleton<IWireRequestHandler, BoardCreateHandler>();
        services.AddSingleton<IWireRequestHandler, BoardCardCreateHandler>();
        services.AddSingleton<IWireRequestHandler, BoardEdgeHandler>();
        services.AddSingleton<IWireRequestHandler, BoardCriteriaAddHandler>();
        services.AddSingleton<IWireRequestHandler, BoardCriteriaListHandler>();

        // Deadline scanner (doc 12, WP11): the job handler the poller runs for kanban.deadline_scan.
        var deadline = new DeadlineScanOptions();
        configuration.GetSection(DeadlineScanOptions.SectionName).Bind(deadline);
        services.TryAddSingleton(deadline);
        services.TryAddSingleton<DeadlineScanHandler>();
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<DeadlineScanHandler>());
        services.AddSingleton(new RecurringJob(DeadlineScanHandler.JobKind, deadline.Interval));

        // Project health feeder (doc 25): blocked share and reopened cards, one health project per board project.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthFactSource, KanbanHealthFactSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthProjectSource, KanbanHealthProjectSource>());
    }
}
