namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>A card changed state, as told to an <see cref="IKanbanTransitionObserver"/>.</summary>
/// <param name="TaskId">The card.</param>
/// <param name="OriginGcId">The card's origin chat.</param>
/// <param name="Title">The card's title.</param>
/// <param name="From">The state it left, or null.</param>
/// <param name="To">The state it entered (lower case, for example <c>review</c> or <c>done</c>).</param>
/// <param name="Reason">The reason the move carried, or null.</param>
/// <param name="EventSeq">The card's event sequence number for this move; a stable part of a message key.</param>
public sealed record KanbanTransitionNotice(Guid TaskId, Guid OriginGcId, string Title, string? From, string To, string? Reason, long EventSeq);

/// <summary>
/// Told after a card's transition is committed and its reason line is written (docs/design/12, "Forge steps in the card's chat"
/// [PROPOSED]). A follower module registers one to say something in the card's chat without the Kanban module knowing it. The call is
/// best effort, like <see cref="IKanbanChangeObserver"/>: a failure never undoes the move and goes to the task service's failure hook.
/// </summary>
public interface IKanbanTransitionObserver
{
    /// <summary>A card moved.</summary>
    /// <param name="notice">What moved.</param>
    /// <param name="ct">Cancellation.</param>
    Task OnTransitionAsync(KanbanTransitionNotice notice, CancellationToken ct);
}
