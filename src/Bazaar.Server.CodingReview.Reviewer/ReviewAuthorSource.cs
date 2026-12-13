using Bazaar.Server.Agents.Data;
using Bazaar.Server.CodingReview.Sources;
using Bazaar.Server.Reputation;

namespace Bazaar.Server.CodingReview.Reviewer;

/// <summary>
/// Who wrote the change under review, for blinding and for the review record (doc 11): the owner of the card the PR serves, named by the agent directory.
/// Each port is optional and resolved on use; with none, the author is unknown and only the chat labels blind the prompt.
/// </summary>
internal sealed class ReviewAuthorSource(IServiceProvider services)
{
    public async Task<ReviewAuthor?> FindAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken)
    {
        if (services.GetService(typeof(IReviewCardLookup)) is not IReviewCardLookup lookup)
        {
            return null;
        }

        var card = await lookup.FindAsync(pullRequest.HeadCommit, pullRequest.Number, cancellationToken).ConfigureAwait(false);
        if (card?.OwnerAgentId is not { } owner)
        {
            return null;
        }

        var listing = services.GetService(typeof(IAgentDirectoryReader)) is IAgentDirectoryReader directory
            ? (await directory.ListActiveAgentsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(a => a.AgentId == owner)
            : null;
        var identity = new AuthorIdentity(owner.ToString("D"), listing?.Name ?? "", listing?.Model ?? "");
        return new ReviewAuthor(owner, card.TaskId, identity);
    }
}

/// <summary>The change's author as the server knows it. Never shown to the reviewer.</summary>
internal sealed record ReviewAuthor(Guid AgentId, Guid CardId, AuthorIdentity Identity);
