using Bazaar.Server.AccountApproval.Abstractions;
using Bazaar.Server.Council.Service;

namespace Bazaar.Server.Council.SiteAccess;

/// <summary>
/// Opens a <c>site_allowlist</c> vote: an ordinary approve/reject motion whose subject is the site's domain. The triage report is
/// kept in <see cref="ISiteTriageStore"/> under the new vote id.
/// </summary>
public sealed class SiteAllowlistMotionService(ICouncilService council, ISiteTriageStore triageStore)
{
    /// <summary>Opens the vote and stores the triage. Returns the vote id.</summary>
    /// <exception cref="ArgumentException">The domain or proposer is blank, or the GC id is empty.</exception>
    public async Task<Guid> OpenAsync(
        string proposerId, SiteTriage triage, Guid gcId, DateTimeOffset deadline, string? subjectAuthorId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(triage);
        ArgumentException.ThrowIfNullOrWhiteSpace(proposerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(triage.Domain);
        if (gcId == Guid.Empty)
        {
            throw new ArgumentException("A site vote runs in a GC.", nameof(gcId));
        }

        var normalised = triage with { Domain = triage.Domain.Trim().ToLowerInvariant() };
        var draft = new MotionDraft(
            SubjectRef: SiteAllowlistMotion.SubjectFor(normalised.Domain),
            Kind: VoteKind.ApproveReject,
            MotionClass: MotionClass.Ordinary,
            Options: [],
            GcId: gcId,
            ProposerId: proposerId,
            SubjectAuthorId: subjectAuthorId,
            Deadline: deadline);

        var voteId = await council.OpenAsync(proposerId, draft, ct).ConfigureAwait(false);
        await triageStore.SaveAsync(voteId, normalised, ct).ConfigureAwait(false);
        return voteId;
    }
}
