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

    /// <summary>
    /// In one transaction, ends the live row <paramref name="endId"/> (when not null) at <paramref name="endsAt"/> if
    /// <paramref name="endVersion"/> is current, then inserts <paramref name="replacement"/>. Returns the inserted row. Returns null, with
    /// nothing written, when the ended row is stale or a live row with the same key exists. Throws
    /// <see cref="OrgCycleException"/> when the insert would close a reports_to cycle; nothing is written then either.
    /// </summary>
    Task<OrgRelation?> ReplaceAsync(Guid? endId, long endVersion, NewOrgRelation replacement, DateTimeOffset endsAt, CancellationToken ct = default);
}

/// <summary>
/// A <c>reports_to</c> insert that would close a cycle within its scope (doc 24 section 2). The store raises it from the cycle
/// rule in migration 0021, identified by constraint name, so a caller can refuse it without matching message text.
/// </summary>
public sealed class OrgCycleException(Guid fromAgentId, Guid toAgentId)
    : Exception("org.reports_to cycle: the report would close a loop through its own chain.")
{
    /// <summary>The agent that would report.</summary>
    public Guid FromAgentId { get; } = fromAgentId;

    /// <summary>The manager it would report to.</summary>
    public Guid ToAgentId { get; } = toAgentId;
}
