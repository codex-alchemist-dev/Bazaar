namespace Bazaar.Server.Org;

/// <summary>
/// The stored org relations the loan service reads and writes (doc 24 section 2). The Postgres provider implements it; the
/// module itself holds no database code.
/// </summary>
public interface IOrgRelationStore : IOrgRelationReader
{
    /// <summary>Reads one relation without locking it.</summary>
    Task<OrgRelation?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Lists the relations of one scope (<paramref name="projectId"/> null means company-wide), oldest first. Ended rows are left
    /// out unless <paramref name="includeEnded"/> is set.
    /// </summary>
    Task<IReadOnlyList<OrgRelation>> ListByScopeAsync(Guid? projectId, bool includeEnded = false, CancellationToken ct = default);

    /// <summary>Inserts a live relation and returns the stored row, or null when a live row with the same key already exists.</summary>
    Task<OrgRelation?> TryInsertAsync(NewOrgRelation relation, CancellationToken ct = default);

    /// <summary>
    /// Ends a live relation at <paramref name="endsAt"/>, if <paramref name="expectedVersion"/> is current. Returns the ended row,
    /// or null when the version is stale or the row is missing or already ended.
    /// </summary>
    Task<OrgRelation?> EndAsync(Guid id, long expectedVersion, DateTimeOffset endsAt, CancellationToken ct = default);
}
