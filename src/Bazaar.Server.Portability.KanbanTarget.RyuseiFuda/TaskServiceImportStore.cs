using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Portability.KanbanTarget;

namespace Bazaar.Server.Portability.KanbanTarget.RyuseiFuda;

/// <summary>
/// Adapter that lets the Kanban import target write through the RyuseiFuda task service. This project is the only place
/// that references the RyuseiFuda implementation; the KanbanTarget project itself references its Abstractions only (doc 40).
/// </summary>
public sealed class TaskServiceImportStore(TaskService tasks) : IImportTaskStore
{
    public async Task<Guid?> CreateFromMessageAsync(Guid projectId, Guid gcId, Guid messageId, string title, string importJobId, CancellationToken ct)
    {
        var result = await tasks.CreateFromMessageAsync(projectId, gcId, messageId, title, TaskActor.SystemActor, importJobId, ct).ConfigureAwait(false);
        return result.TaskId;
    }

    public async Task<bool> MoveToReadyAsync(Guid taskId, CancellationToken ct)
    {
        var task = await tasks.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        if (task is null) return false;
        var result = await tasks.TransitionAsync(taskId, TaskState.Ready, TaskActor.SystemActor, "imported", task.Version, ct).ConfigureAwait(false);
        return result.Status == TransitionStatus.Applied;
    }
}
