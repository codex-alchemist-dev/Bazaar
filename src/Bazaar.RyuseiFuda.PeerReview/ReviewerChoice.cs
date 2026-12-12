namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>Picks the reviewer among the candidates (docs/design/12, "Peer review of cards in Review").</summary>
public static class ReviewerChoice
{
    /// <summary>An agent that may wake now first, then the fewest pending items, then the lowest id. Null for no candidates.</summary>
    public static ReviewerCandidate? Pick(IEnumerable<ReviewerCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return candidates.OrderByDescending(c => c.CanWakeNow).ThenBy(c => c.Pending).ThenBy(c => c.AgentId).FirstOrDefault();
    }
}
