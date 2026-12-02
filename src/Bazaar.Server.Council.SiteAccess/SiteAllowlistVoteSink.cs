using Bazaar.Server.AccountApproval.Abstractions;
using Bazaar.Server.Council.Service;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Council.SiteAccess;

/// <summary>
/// Passes a decided <c>site_allowlist</c> vote to <see cref="ISiteAccessDecider"/> (doc 59 section 7). Other subjects are ignored.
/// A vote with no stored triage, or whose triage names another domain, decides nothing, so the site stays Deny. A vote the owner
/// resolved after escalation is not passed on: the owner has already decided it.
/// </summary>
public sealed partial class SiteAllowlistVoteSink(
    ISiteTriageStore? triageStore = null, ISiteAccessDecider? decider = null, ILogger<SiteAllowlistVoteSink>? logger = null) : IDecidedVoteSink
{
    private readonly ILogger _logger = (ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    /// <inheritdoc />
    public async Task PublishAsync(DecidedVote vote, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vote);
        var domain = SiteAllowlistMotion.DomainOf(vote.SubjectRef);
        if (domain is null)
        {
            return;
        }

        if (vote.DecidedBy == "owner")
        {
            LogOwnerDecided(_logger, vote.VoteId);
            return;
        }

        if (decider is null || triageStore is null)
        {
            LogNoDecider(_logger, vote.VoteId);
            return;
        }

        var triage = await triageStore.FindAsync(vote.VoteId, ct).ConfigureAwait(false);
        if (triage is null || !string.Equals(triage.Domain, domain, StringComparison.OrdinalIgnoreCase))
        {
            LogNoTriage(_logger, vote.VoteId);
            return;
        }

        var result = new SiteVoteResult(
            SiteVoteResult.SiteAllowlistMotion,
            domain,
            vote.VoteId.ToString("D"),
            Finished: true,
            Eligible: vote.Eligible,
            Approve: Count(vote, ApprovalChoices.Yes),
            Reject: Count(vote, ApprovalChoices.No),
            Abstain: Count(vote, ApprovalChoices.Abstain));
        await decider.DecideAsync(triage, result, ct).ConfigureAwait(false);
    }

    private static int Count(DecidedVote vote, string choice) => vote.FinalCounts.GetValueOrDefault(choice);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Site vote {VoteId} has no matching triage; the site stays Deny.")]
    private static partial void LogNoTriage(ILogger logger, Guid voteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Site vote {VoteId} was decided but no site access policy or triage store is loaded; the site stays Deny.")]
    private static partial void LogNoDecider(ILogger logger, Guid voteId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Site vote {VoteId} was resolved by the owner; no site decision is recorded here.")]
    private static partial void LogOwnerDecided(ILogger logger, Guid voteId);
}
