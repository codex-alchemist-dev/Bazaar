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

/// <summary>An agent that could review: an active member of the card's GC with a reviewer role.</summary>
public sealed record ReviewerCandidate(Guid AgentId, string Name, bool CanWakeNow, int Pending);

/// <summary>What the review pass reads and writes. The production adapter is <see cref="PeerReviewWorld"/>; tests use a fake.</summary>
public interface IPeerReviewWorld
{
    /// <summary>Cards in Review on the served boards (all boards when the list is empty).</summary>
    Task<IReadOnlyList<ReviewCard>> ReadReviewCardsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct);

    /// <summary>
    /// The agents that may review the card: active members of its origin GC, an agent, not the assignee, with one of
    /// <paramref name="roles"/>. Empty when the GC is archived or missing.
    /// </summary>
    Task<IReadOnlyList<ReviewerCandidate>> ReviewersAsync(ReviewCard card, IReadOnlyCollection<string> roles, CancellationToken ct);

    /// <summary>
    /// Posts the request message in the card's GC, mentioning <paramref name="reviewerId"/>, keyed <paramref name="key"/>. The assignee's
    /// name is plain text in the message. Returns true when the message is in the GC (a repeat counts).
    /// </summary>
    Task<bool> PostRequestAsync(ReviewCard card, ReviewerCandidate reviewer, string key, CancellationToken ct);
}
