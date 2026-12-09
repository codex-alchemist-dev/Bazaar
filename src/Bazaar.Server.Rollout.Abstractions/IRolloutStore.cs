namespace Bazaar.Server.Rollout;

/// <summary>
/// The durable store of release records (doc 49 section 6). The Postgres provider implements it. There is no in-memory production
/// implementation: without a store the rollout driver reports itself degraded and no release moves (fail closed).
/// Every database failure surfaces as <see cref="IOException"/>.
/// </summary>
public interface IRolloutStore
{
    /// <summary>The record for a release id, or null.</summary>
    ValueTask<RolloutRecord?> GetAsync(string releaseId, CancellationToken cancellationToken);

    /// <summary>Inserts a new record at revision 1. Returns false when the id exists.</summary>
    ValueTask<bool> TryInsertAsync(RolloutRecord record, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the record when the stored revision equals <paramref name="expectedRevision"/>; the stored revision becomes that plus one.
    /// Returns false when the revision moved (another writer won).
    /// </summary>
    ValueTask<bool> TryReplaceAsync(RolloutRecord record, long expectedRevision, CancellationToken cancellationToken);

    /// <summary>Records of status rolling, and halted records whose alert is not yet delivered, oldest first.</summary>
    ValueTask<IReadOnlyList<RolloutRecord>> ListNeedingAttentionAsync(CancellationToken cancellationToken);

    /// <summary>All records for a version on any channel (used to refuse proposing a halted version again).</summary>
    ValueTask<IReadOnlyList<RolloutRecord>> ListByVersionAsync(string version, CancellationToken cancellationToken);

    /// <summary>The newest complete record on a channel other than <paramref name="excludeReleaseId"/>, the baseline build. Null when none.</summary>
    ValueTask<RolloutRecord?> GetLatestCompleteAsync(string channel, string excludeReleaseId, CancellationToken cancellationToken);

    /// <summary>The newest records first, at most <paramref name="limit"/>, for the fleet view.</summary>
    ValueTask<IReadOnlyList<RolloutRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken);
}
