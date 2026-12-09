using Cdax.Settings;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>
/// Resolves the task service's operator and project settings (doc 12, Settings) for one project. The service asks on each
/// move, pin and blocker change, so an owner's change applies at the next call with no restart.
/// </summary>
public interface ITaskPolicySource
{
    Task<TaskServiceOptions> GetAsync(Guid projectId, CancellationToken cancellationToken = default);
}

/// <summary>Options that never change. Used by tests and by hosts that have no settings store.</summary>
public sealed class FixedTaskPolicySource(TaskServiceOptions options) : ITaskPolicySource
{
    private readonly TaskServiceOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    public Task<TaskServiceOptions> GetAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(_options);
}

/// <summary>
/// Reads the <c>kanban.*</c> keys the task service applies from the settings store. Project keys are scoped by the project id;
/// <c>kanban.max_blockers_per_task</c> is an install key and reads with the empty scope.
/// </summary>
public sealed class SettingStoreTaskPolicySource(ISettingStore store) : ITaskPolicySource
{
    private readonly ISettingStore _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<TaskServiceOptions> GetAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var scope = projectId.ToString();
        return new TaskServiceOptions
        {
            AutoReady = await _store.GetAsync(KanbanSettings.AutoReady, scope, cancellationToken).ConfigureAwait(false),
            ReviewMinLinks = await _store.GetAsync(KanbanSettings.ReviewMinLinks, scope, cancellationToken).ConfigureAwait(false),
            ReviewerUngatedDone = await _store.GetAsync(KanbanSettings.ReviewerUngatedDone, scope, cancellationToken).ConfigureAwait(false),
            AcceptanceRequired = await _store.GetAsync(KanbanSettings.AcceptanceRequired, scope, cancellationToken).ConfigureAwait(false),
            PinPermission = await _store.GetAsync(KanbanSettings.PinPermission, scope, cancellationToken).ConfigureAwait(false),
            MaxBlockersPerTask = await _store.GetAsync(KanbanSettings.MaxBlockersPerTask, string.Empty, cancellationToken).ConfigureAwait(false),
            MaxTasksPerProject = await _store.GetAsync(KanbanSettings.MaxTasksPerProject, string.Empty, cancellationToken).ConfigureAwait(false),
        };
    }
}
