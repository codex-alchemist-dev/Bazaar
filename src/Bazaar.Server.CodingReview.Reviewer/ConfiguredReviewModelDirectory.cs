using Bazaar.Server.CodingRunner;

namespace Bazaar.Server.CodingReview.Reviewer;

/// <summary>
/// The reviewer pool for an author model (doc 17, "Review flow and subagents"): the union of the model whitelists of the agents whose model is the
/// author's, so the chooser never offers a model the author could not use (doc 05). An unknown author model gives no pool, so no review runs.
/// </summary>
internal sealed class ConfiguredReviewModelDirectory(ICodingAgentModels models, ReviewerOptions options) : IReviewModelDirectory
{
    public Task<ReviewerPool?> GetPoolAsync(string authorModelId, CancellationToken cancellationToken)
    {
        var authors = models.All().Where(m => string.Equals(m.ModelId, authorModelId, StringComparison.Ordinal)).ToList();
        if (authors.Count == 0)
        {
            return Task.FromResult<ReviewerPool?>(null);
        }

        var candidates = authors.SelectMany(a => a.ModelWhitelist).Distinct(StringComparer.Ordinal)
            .Select(id => new ReviewModelOption(id, options.FamilyOf(id))).ToList();
        return Task.FromResult<ReviewerPool?>(new ReviewerPool(authorModelId, options.FamilyOf(authorModelId), candidates));
    }
}
