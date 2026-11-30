namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>
/// Told after a card write commits (doc 12, doc 25 Digital Twin: "Kanban edit"). A follower module, such as the Twin's Kanban
/// adapter, registers one to learn which project's board changed without the Kanban module knowing it. The call is best effort:
/// it runs after the change is committed, so a failure never rolls the change back, and the task service reports it to its
/// failure hook instead of the caller. Several observers may be registered; each is called.
/// </summary>
public interface IKanbanChangeObserver
{
    /// <summary>A card of <paramref name="projectId"/>'s board was created or changed.</summary>
    /// <param name="projectId">The project whose board changed.</param>
    /// <param name="ct">Cancellation.</param>
    Task OnBoardChangedAsync(Guid projectId, CancellationToken ct);
}
