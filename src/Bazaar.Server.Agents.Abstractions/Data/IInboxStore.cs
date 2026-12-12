namespace Bazaar.Server.Agents.Data;

/// <summary>Durable access to <c>inbox_item</c> (doc 06, "Wake model"). Priority is supplied by the caller.</summary>
public interface IInboxStore
{
    /// <summary>Adds a pending item. Returns false when an item with the same dedupe key already exists (a no-op, doc 06).</summary>
    Task<bool> EnqueueAsync(InboxEnqueue item, CancellationToken ct = default);

    /// <summary>
    /// Reads up to <paramref name="limit"/> due pending items, in the order <see cref="ClaimAsync"/> claims them
    /// (priority, due time, id). Nothing is claimed or locked, so a caller can read the batch and claim it later by id.
    /// </summary>
    Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct = default);

    /// <summary>
    /// Reads up to <paramref name="limit"/> agents that have at least one due pending item and whose agent state allows waking
    /// (<c>active</c>; an <c>onboarding</c> agent only for a due <c>onboarding</c> item, doc 06 "Onboarding of hired agents"; resting, created and retired agents do not wake, doc 06 "Lifecycle"). Ordered by each
    /// agent's best due priority, then its oldest due time. Read only: no lock and no claim.
    /// </summary>
    Task<IReadOnlyList<DueAgent>> PeekDueAgentsAsync(int limit, CancellationToken ct = default);

    /// <summary>
    /// Claims up to <paramref name="limit"/> due pending items for <paramref name="holder"/>, highest priority first.
    /// Rows locked by another claim are skipped, so two claims never get the same item.
    /// </summary>
    Task<IReadOnlyList<InboxRow>> ClaimAsync(Guid agentId, string holder, int limit, CancellationToken ct = default);

    /// <summary>
    /// Claims the named due items that are still pending, for a turn whose caller chose them (doc 06 "Turn loop" step 1).
    /// Items in any other state are skipped. Returns the ids this call claimed, which may be fewer than <paramref name="ids"/>.
    /// </summary>
    Task<IReadOnlyList<Guid>> ClaimByIdAsync(Guid agentId, string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>Marks items claimed by <paramref name="holder"/> as done. Returns how many changed.</summary>
    Task<int> CompleteAsync(string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>Returns every item claimed by <paramref name="holder"/> to pending. Used when a turn fails or is recovered.</summary>
    Task<int> ReleaseAsync(string holder, CancellationToken ct = default);

    /// <summary>How many of the agent's items are in <paramref name="state"/>.</summary>
    Task<int> CountAsync(Guid agentId, InboxState state, CancellationToken ct = default);
}
