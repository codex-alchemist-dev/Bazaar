using Bazaar.RyuseiFuda.Kanban;
using Cdax.Core;

namespace Bazaar.Server.Reimport.KanbanTarget.RyuseiFuda;

/// <summary>Says whether a human principal is the install's owner. The owner's task rights are the owner's alone, so the default says no.</summary>
public interface IReimportOwnerCheck
{
    /// <summary>True when <paramref name="user"/> is the owner.</summary>
    bool IsOwner(Principal user);
}

/// <summary>The default owner check: nobody is the owner, so a human principal acts with the system actor's narrow rights (fail closed).</summary>
public sealed class FailClosedOwnerCheck : IReimportOwnerCheck
{
    /// <inheritdoc />
    public bool IsOwner(Principal user) => false;
}

/// <summary>
/// Adapter that lets the Kanban re-import target write through the RyuseiFuda task service (doc 76 section 6.4). This project is the only
/// place that references the RyuseiFuda implementation. Every write is a normal task-service transition or assignment, so the transition
/// table, the gates and the events apply. A principal maps to a task actor without gaining rights: an agent id that is a GUID is that agent,
/// the owner (per <see cref="IReimportOwnerCheck"/>) is the owner, and everyone else is the system actor, which may only move Backlog to Ready.
/// </summary>
public sealed class TaskServiceReimportBoard(TaskService tasks, IReimportOwnerCheck owners) : IKanbanReimportBoard
{
    /// <inheritdoc />
    public async ValueTask<KanbanTaskView?> GetAsync(Guid taskId, CancellationToken ct)
    {
        var task = await tasks.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        return task is null ? null : new KanbanTaskView(StateText(task.State), task.OwnerAgentId, task.Version);
    }

    /// <inheritdoc />
    public async ValueTask<KanbanBoardResult> TransitionAsync(
        Guid taskId, string state, Principal actor, string via, long expectedVersion, CancellationToken ct)
    {
        if (!TryState(state, out var target))
        {
            return KanbanBoardResult.Refused("kanban_unknown_state");
        }

        var result = await tasks.TransitionAsync(taskId, target, ActorOf(actor), via, expectedVersion, ct).ConfigureAwait(false);
        return Map(result);
    }

    /// <inheritdoc />
    public async ValueTask<KanbanBoardResult> AssignAsync(Guid taskId, Guid? ownerAgentId, Principal actor, long expectedVersion, CancellationToken ct) =>
        Map(await tasks.AssignAsync(taskId, ownerAgentId, ActorOf(actor), expectedVersion, ct).ConfigureAwait(false));

    internal TaskActor ActorOf(Principal actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return actor.Kind switch
        {
            PrincipalKind.Agent when Guid.TryParse(actor.Id, out var agent) => new TaskActor(TaskActorKind.Agent, agent),
            PrincipalKind.User when owners.IsOwner(actor) && Guid.TryParse(actor.Id, out var owner) => new TaskActor(TaskActorKind.Owner, owner),
            _ => TaskActor.SystemActor,
        };
    }

    internal static string StateText(TaskState state) => state switch
    {
        TaskState.Backlog => "backlog",
        TaskState.Ready => "ready",
        TaskState.InProgress => "in_progress",
        TaskState.Review => "review",
        TaskState.Done => "done",
        _ => KanbanStates.Withdrawn,
    };

    internal static bool TryState(string text, out TaskState state)
    {
        (var found, state) = text switch
        {
            "backlog" => (true, TaskState.Backlog),
            "ready" => (true, TaskState.Ready),
            "in_progress" => (true, TaskState.InProgress),
            "review" => (true, TaskState.Review),
            "done" => (true, TaskState.Done),
            _ => (false, TaskState.Backlog),
        };
        return found;
    }

    private static KanbanBoardResult Map(TransitionResult result) => result.Status switch
    {
        TransitionStatus.Applied => KanbanBoardResult.Applied(result.Version ?? 0),
        TransitionStatus.Conflict => KanbanBoardResult.Refused("kanban_version_conflict", "The task changed while the re-import was being applied."),
        _ => KanbanBoardResult.Refused(
            "kanban_" + SnakeCase(result.Outcome.ToString()),
            result.UnfinishedBlockers.Count > 0 ? $"{result.UnfinishedBlockers.Count} blocker(s) are not done." : null),
    };

    private static string SnakeCase(string pascal) =>
        string.Concat(pascal.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
