namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>Picks the reviewer among the candidates (docs/design/12, "Peer review of cards in Review").</summary>
public static class ReviewerChoice
{
    /// <summary>A member of the chat first, then an agent that may wake now, then the fewest pending items, then the lowest id. Null for no candidates.</summary>
    public static ReviewerCandidate? Pick(IEnumerable<ReviewerCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return candidates.OrderByDescending(c => c.IsMember).ThenByDescending(c => c.CanWakeNow).ThenBy(c => c.Pending).ThenBy(c => c.AgentId).FirstOrDefault();
    }
}
