namespace Bazaar.Server.CodingReview.Sources;

/// <summary>The board card a pull request serves: its title and the group chat message it was pinned from.</summary>
/// <param name="TaskId">The card's task id.</param>
/// <param name="Title">The card title (untrusted text, written by a person or an agent).</param>
/// <param name="OriginGcId">The group chat the card came from.</param>
/// <param name="OriginMessageId">The pinned message, or null when the card was not pinned from one.</param>
/// <param name="OwnerAgentId">The agent that owns the card, taken as the change's author for blind review (doc 11); null when unowned.</param>
public sealed record ReviewCard(Guid TaskId, string Title, Guid OriginGcId, Guid? OriginMessageId, Guid? OwnerAgentId = null);

/// <summary>
/// Port: finds the board card a pull request serves (doc 12, "Commit links"; doc 17, "Review flow and subagents"). A card carries a
/// <c>commit</c> link for each commit an agent made on its branch and a <c>pr</c> link once a draft PR is open. The Postgres module
/// implements it; a host without it answers no card, and the review runs without the decision context.
/// </summary>
public interface IReviewCardLookup
{
    /// <summary>The card linked to the head commit, else to the PR number; null when none.</summary>
    Task<ReviewCard?> FindAsync(string headCommit, int pullRequestNumber, CancellationToken cancellationToken);
}
