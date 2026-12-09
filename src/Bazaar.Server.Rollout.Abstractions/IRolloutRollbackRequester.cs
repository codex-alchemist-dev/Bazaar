namespace Bazaar.Server.Rollout;

/// <summary>What a rollback request names. Identifiers only.</summary>
/// <param name="ReleaseId">The halted build's release id.</param>
/// <param name="Version">The halted version.</param>
/// <param name="Channel">The channel word.</param>
/// <param name="Rings">The rings whose installs roll back to the previous snapshot (canary and early only; never broad).</param>
/// <param name="DecisionDigest">The digest of the halt decision, for the audit trail.</param>
public sealed record RolloutRollbackRequest(string ReleaseId, string Version, string Channel, IReadOnlyList<string> Rings, string DecisionDigest);

/// <summary>
/// Rolls installs on a halted build back to the previous snapshot (doc 49 section 6; owner decision 2026-12-09: automatic for the canary and
/// early rings, off for broad). The Kodo slot-switch runbook and the update policy engine are the implementers. Without one composed the driver
/// records that no rollback ran and the alert carries the manual-rollback offer.
/// </summary>
public interface IRolloutRollbackRequester
{
    /// <summary>
    /// Asks for the rollback. Returns true once the request is accepted (queued or done); false or a throw means "not yet" and the job
    /// asks again on its next tick. Asking twice for the same release must be safe.
    /// </summary>
    ValueTask<bool> RequestRollbackAsync(RolloutRollbackRequest request, CancellationToken cancellationToken);
}
