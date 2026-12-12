using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;

namespace Bazaar.Server.CodingReview.Reviewer;

/// <summary>The agent a review runs and posts as: the configured id, else the first active agent holding the reviewer role (doc 06 roster).</summary>
internal sealed class ReviewerAgentSource(IServiceProvider services, ReviewerOptions options)
{
    private const string _module = "coding-review-reviewer";

    public async Task<Guid> ResolveAsync(CancellationToken cancellationToken)
    {
        if (options.AgentId is { } configured)
        {
            return configured;
        }

        var directory = services.GetService(typeof(IAgentDirectoryReader)) as IAgentDirectoryReader
            ?? throw new PartUnavailableException(new DegradedPart(_module, "reviewer-agent", [nameof(IAgentDirectoryReader)]));
        var agents = await directory.ListActiveAgentsAsync(cancellationToken).ConfigureAwait(false);
        var reviewer = agents.FirstOrDefault(a => string.Equals(a.Role, options.Role, StringComparison.OrdinalIgnoreCase));
        return reviewer?.AgentId
            ?? throw new PartUnavailableException(new DegradedPart(_module, "reviewer-agent", [$"an agent with the role {options.Role}"]));
    }
}
