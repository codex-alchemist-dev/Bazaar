using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Reimport.KanbanTarget;

/// <summary>
/// The Kanban re-import target as a provider module (doc 76 sections 6.1 and 6.4): it adds <see cref="KanbanTaskTarget"/> to the set of
/// <see cref="IReimportTarget"/>s the Reimport service writes through. Until a host binds a board adapter the target is read-only and
/// reports every task as not writable, so nothing is written (fail closed).
/// </summary>
public sealed class ReimportKanbanTargetComponent : ICdaxModule
{
    /// <summary>The manifest. Optional and off by default.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reimport-kanban-target",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["reimport"],
        Provides: ["reimport-target:kanban_task"],
        SoftDependsOn: ["kanban", "reimport-kanban-target-ryusei-fuda"],
        EnabledByDefault: false,
        Description: "Re-imports Kanban task columns and assignees through the board's own transition and assignment path.",
        Tags: ["reimport", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Of("board-bound", sp =>
            sp.GetService<IKanbanReimportBoard>() is null or FailClosedKanbanBoard ? ProbeOutcome.NotWired : ProbeOutcome.Ok));
        services.TryAddSingleton<IKanbanReimportBoard, FailClosedKanbanBoard>();
        services.AddSingleton<IReimportTarget>(sp => new KanbanTaskTarget(sp.GetRequiredService<IKanbanReimportBoard>()));
    }
}

/// <summary>The default board: it has no tasks and refuses every write, until a host binds the task service adapter.</summary>
public sealed class FailClosedKanbanBoard : IKanbanReimportBoard
{
    /// <summary>The refusal code.</summary>
    public const string Unavailable = "kanban_unavailable";

    /// <inheritdoc />
    public ValueTask<KanbanTaskView?> GetAsync(Guid taskId, CancellationToken ct) => ValueTask.FromResult<KanbanTaskView?>(null);

    /// <inheritdoc />
    public ValueTask<KanbanBoardResult> TransitionAsync(Guid taskId, string state, Principal actor, string via, long expectedVersion, CancellationToken ct) =>
        ValueTask.FromResult(KanbanBoardResult.Refused(Unavailable));

    /// <inheritdoc />
    public ValueTask<KanbanBoardResult> AssignAsync(Guid taskId, Guid? ownerAgentId, Principal actor, long expectedVersion, CancellationToken ct) =>
        ValueTask.FromResult(KanbanBoardResult.Refused(Unavailable));
}
