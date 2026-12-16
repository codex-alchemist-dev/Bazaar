namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>
/// Operator configuration under <c>Bazaar:PeerReview</c> (docs/design/12, "Peer review of cards in Review" [PROPOSED]). Off until
/// <see cref="Enabled"/> is true, so a fresh install behaves as before.
/// </summary>
public sealed class PeerReviewOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:PeerReview";

    /// <summary>Whether the pass runs. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>Boards to serve. Empty serves every board.</summary>
    public List<Guid> ProjectIds { get; set; } = [];

    /// <summary>Most cards one pass reads from the boards, in one bounded query (the oldest first). A backlog past it is read on later passes as cards move.</summary>
    public int MaxCardsPerPass { get; set; } = 500;

    /// <summary>Time between passes.</summary>
    public TimeSpan PassInterval { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Roles (case-insensitive) that may review. A reviewer must also be an active member of the card's GC.</summary>
    public List<string> ReviewerRoles { get; set; } = ["Reviewer"];

    /// <summary>
    /// When no member of the card's GC has a reviewer role, add a reviewer-role agent to the GC (a visible member_added line) and ask it there. Hiring adds nobody
    /// to a chat, so without this a fresh team never gets a review. Default true.
    /// </summary>
    public bool AddReviewerToChat { get; set; } = true;

    /// <summary>Most requests one pass posts.</summary>
    public int MaxRequestsPerPass { get; set; } = 5;

    /// <summary>
    /// How long a request may stay unanswered (the card still in Review at the same version) before the reviewer is asked again in the same GC, and again
    /// before the card goes to another reviewer. Zero turns re-asking and reassigning off. Default 30 minutes. The clock is process-local: a restart starts it again.
    /// </summary>
    public TimeSpan ReAskAfter { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Reminders to the same reviewer before the card is given to another one. Default 1; zero reassigns at the first timeout.</summary>
    public int MaxReAsks { get; set; } = 1;

    /// <summary>Checks the values. Throws <see cref="ArgumentException"/> for one that cannot work.</summary>
    public void Validate()
    {
        if (PassInterval <= TimeSpan.Zero)
        {
            throw new ArgumentException("PassInterval must be positive.", nameof(PassInterval));
        }

        if (MaxCardsPerPass < 1)
        {
            throw new ArgumentException("MaxCardsPerPass must be at least 1.", nameof(MaxCardsPerPass));
        }

        if (ReAskAfter < TimeSpan.Zero)
        {
            throw new ArgumentException("ReAskAfter must not be negative.", nameof(ReAskAfter));
        }

        if (MaxReAsks < 0)
        {
            throw new ArgumentException("MaxReAsks must not be negative.", nameof(MaxReAsks));
        }

        if (MaxRequestsPerPass < 1)
        {
            throw new ArgumentException("MaxRequestsPerPass must be at least 1.", nameof(MaxRequestsPerPass));
        }

        if (ReviewerRoles.Count == 0 || ReviewerRoles.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("ReviewerRoles needs at least one non-blank role.", nameof(ReviewerRoles));
        }
    }
}
