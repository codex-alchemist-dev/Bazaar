namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>A card in Review, with what the request message names.</summary>
public sealed record ReviewCard(
    Guid TaskId,
    Guid ProjectId,
    string Title,
    Guid OriginGcId,
    Guid? AssigneeId,
    long Version,
    IReadOnlyList<string> PrLinks,
    IReadOnlyList<string> CommitLinks);

/// <summary>An agent that could review: an agent with a reviewer role. <see cref="IsMember"/> is false when it is not yet in the card's GC and would be added.</summary>
public sealed record ReviewerCandidate(Guid AgentId, string Name, bool CanWakeNow, int Pending, bool IsMember = true);

/// <summary>What the review pass reads and writes. The production adapter is <see cref="PeerReviewWorld"/>; tests use a fake.</summary>
public interface IPeerReviewWorld
{
    /// <summary>Cards in Review on the served boards (all boards when the list is empty).</summary>
    Task<IReadOnlyList<ReviewCard>> ReadReviewCardsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct);

    /// <summary>
    /// The agents that may review the card: agents, not the assignee, not retired, with one of <paramref name="roles"/>. Members of the card's origin GC
    /// come first; with <paramref name="addToChat"/> an agent that is not a member is a candidate too (it is added in the open). Empty when the GC is archived or missing.
    /// </summary>
    Task<IReadOnlyList<ReviewerCandidate>> ReviewersAsync(ReviewCard card, IReadOnlyCollection<string> roles, bool addToChat, CancellationToken ct);

    /// <summary>
    /// Posts the request message in the card's GC (first adding the reviewer to it with a visible member_added event when it is not a member), mentioning <paramref name="reviewerId"/>, keyed <paramref name="key"/>. The assignee's
    /// name is plain text in the message. Returns true when the message is in the GC (a repeat counts).
    /// </summary>
    Task<bool> PostRequestAsync(ReviewCard card, ReviewerCandidate reviewer, string key, CancellationToken ct);

    /// <summary>
    /// Posts a follow-up in the card's GC keyed <paramref name="key"/>: a reminder to <paramref name="reviewer"/> (<paramref name="previousReviewerName"/> null), or a
    /// request to a new reviewer after <paramref name="previousReviewerName"/> did not answer. Joins the reviewer first when it is not a member. True when the message is in the GC.
    /// </summary>
    Task<bool> PostFollowUpAsync(ReviewCard card, ReviewerCandidate reviewer, string key, int reminder, string? previousReviewerName, CancellationToken ct);
}
