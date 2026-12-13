namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>Why a card's owner is being told in the chat.</summary>
public enum AssignAnnouncementKind
{
    /// <summary>The card was assigned to the agent.</summary>
    Assigned,

    /// <summary>The agent already owns the card, which stalled; it is asked to pick it up again (doc 12, "Resume of stalled In progress cards").</summary>
    Resumed,
}

/// <summary>
/// One visible line about a card and its owner (doc 12, "Visible assignment line" [PROPOSED]). <see cref="Key"/> is the idempotency key:
/// a repeat of the same key posts nothing.
/// </summary>
/// <param name="TaskId">The card.</param>
/// <param name="GcId">The card's origin GC, where the line is posted.</param>
/// <param name="Title">The card's title.</param>
/// <param name="Agent">The agent the line pings.</param>
/// <param name="Actor">Who made the change.</param>
/// <param name="Kind">Assigned or resumed.</param>
/// <param name="Key">The idempotency key, unique per change.</param>
/// <param name="Reason">Why, when the caller said so.</param>
public sealed record AssignAnnouncement(
    Guid TaskId, Guid GcId, string Title, Guid Agent, TaskActor Actor, AssignAnnouncementKind Kind, string Key, string? Reason);

/// <summary>
/// Says a card's owner change out loud in the card's chat, as one message that mentions the agent. Owner ruling 2026-12-12: GCs are visual, and no
/// wake hides in a queue. The task service calls it after the change commits; a failure never rolls the change back.
/// </summary>
public interface IAssignAnnouncer
{
    /// <summary>Posts the line. A repeat of <see cref="AssignAnnouncement.Key"/> posts nothing.</summary>
    Task AnnounceAsync(AssignAnnouncement announcement, CancellationToken ct);
}

/// <summary>Options of an assignment (doc 12, "Visible assignment line" [PROPOSED]).</summary>
/// <param name="Announce">Post the visible line. A caller whose own message already pings the agent (<c>kanban.hand_off</c>) sets this false so there is one line.</param>
/// <param name="Reason">Why, shown after the card in the line.</param>
public sealed record AssignOptions(bool Announce = true, string? Reason = null)
{
    /// <summary>Announce, no reason.</summary>
    public static AssignOptions Default { get; } = new();
}
