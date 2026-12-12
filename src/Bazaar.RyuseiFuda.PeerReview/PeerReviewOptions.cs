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

    /// <summary>Time between passes.</summary>
    public TimeSpan PassInterval { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Roles (case-insensitive) that may review. A reviewer must also be an active member of the card's GC.</summary>
    public List<string> ReviewerRoles { get; set; } = ["Reviewer"];

    /// <summary>Most requests one pass posts.</summary>
    public int MaxRequestsPerPass { get; set; } = 5;

    /// <summary>Checks the values. Throws <see cref="ArgumentException"/> for one that cannot work.</summary>
    public void Validate()
    {
        if (PassInterval <= TimeSpan.Zero)
        {
            throw new ArgumentException("PassInterval must be positive.", nameof(PassInterval));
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
