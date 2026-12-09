namespace Bazaar.Server.Compliance;

/// <summary>
/// Storage for data-subject requests. The shipped implementation is Postgres (<c>Bazaar.Server.Compliance.Postgres</c>). When no
/// store is composed the compliance module reports itself unavailable and runs nothing. There is no in-memory store in production.
/// </summary>
public interface IDsrStore
{
    /// <summary>Stores a new request. Throws when the id exists.</summary>
    Task AddAsync(DataSubjectRequest request, CancellationToken ct = default);

    /// <summary>The request with <paramref name="id"/>, or null.</summary>
    Task<DataSubjectRequest?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Replaces the stored request when its stored status is still <paramref name="expectedStatus"/>. Returns false when the request is
    /// missing or another caller changed its status first, so two fulfilments never both run.
    /// </summary>
    Task<bool> TryUpdateAsync(DataSubjectRequest request, DsrStatus expectedStatus, CancellationToken ct = default);

    /// <summary>Requests, newest first, at most <paramref name="limit"/>, optionally only those with <paramref name="status"/>.</summary>
    Task<IReadOnlyList<DataSubjectRequest>> ListAsync(DsrStatus? status, int limit, CancellationToken ct = default);

    /// <summary>Requests received in <paramref name="from"/> (inclusive) to <paramref name="until"/> (exclusive), oldest first.</summary>
    Task<IReadOnlyList<DataSubjectRequest>> ListReceivedAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default);
}
