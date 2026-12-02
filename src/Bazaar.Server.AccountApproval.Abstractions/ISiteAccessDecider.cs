namespace Bazaar.Server.AccountApproval.Abstractions;

/// <summary>
/// Applies the site access policy to a finished Council <c>site_allowlist</c> vote (doc 59 section 7). The Council site adapter
/// calls it; it audits the decision and hands anything the vote does not settle to the owner.
/// </summary>
public interface ISiteAccessDecider
{
    /// <summary>Decides one vote. A vote that is not finished yet is returned as pending and is not audited.</summary>
    Task<SiteAccessDecision> DecideAsync(SiteTriage triage, SiteVoteResult vote, CancellationToken ct = default);
}
