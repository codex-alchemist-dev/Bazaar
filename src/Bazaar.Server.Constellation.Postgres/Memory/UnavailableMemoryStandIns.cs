using Bazaar.Contracts.Memory;
using Bazaar.Degradation;
using Bazaar.Server.Constellation.Memory.ReadLog;
using Bazaar.Server.Constellation.Memory.Context;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>
/// The graph store while the audit log is missing (docs/design/BAZAAR-COMPONENTS.md section 4.3). Reads go to the real store, because
/// they change nothing. Writes and rollbacks refuse, so no graph change is ever stored unaudited (fail closed).
/// </summary>
/// <param name="inner">The real store, used for reads.</param>
/// <param name="part">The degraded part, named in the refusal.</param>
public sealed class AuditRequiredMemoryGraphStore(IMemoryGraphStore inner, DegradedPart part) : IMemoryGraphStore
{
    private readonly IMemoryGraphStore _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly DegradedPart _part = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task StoreRevisionAsync(MemoryGraphRevision revision, CancellationToken ct) =>
        Task.FromException(new PartUnavailableException(_part));

    /// <inheritdoc />
    public Task<bool> ActivateRevisionAsync(string noteId, long version, CancellationToken ct) =>
        Task.FromException<bool>(new PartUnavailableException(_part));

    /// <inheritdoc />
    public Task<IReadOnlyList<MemoryGraphRevision>> GetActiveAsync(IReadOnlyCollection<string> noteIds, CancellationToken ct) =>
        _inner.GetActiveAsync(noteIds, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<MemoryGraphRevision>> ListRevisionsAsync(string noteId, CancellationToken ct) =>
        _inner.ListRevisionsAsync(noteId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<MemoryGraphRevision>> ListRevisionsByDocAsync(Guid docId, CancellationToken ct) =>
        _inner.ListRevisionsByDocAsync(docId, ct);
}

/// <summary>The memory context service while the audit log is missing: every call answers "unavailable" and returns no memory.</summary>
/// <param name="part">The degraded part, named in the answer.</param>
public sealed class UnavailableMemoryContextService(DegradedPart part) : IMemoryContextService
{
    private readonly DegradedPart _part = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<MemoryContextOutcome> RetrieveAsync(MemoryContextCaller caller, MemoryContextRequest request, CancellationToken ct) =>
        Task.FromResult(MemoryContextOutcome.Fail(MemoryContextErrorCodes.Unavailable, $"Memory context is {_part.Reason}."));
}

/// <summary>The owner-read log while the audit log is missing: recording refuses (so the read is refused) and the reader is empty.</summary>
/// <param name="part">The degraded part, or null when it could not be named.</param>
public sealed class UnavailableMemoryReadLog(DegradedPart? part) : IMemoryReadLog, IMemoryReadLogReader
{
    /// <inheritdoc />
    public Task RecordAsync(IReadOnlyList<MemoryReadEntry> entries, CancellationToken ct) =>
        Task.FromException(new MemoryReadLogException($"The memory read could not be logged: the read log is {part?.Reason ?? "unavailable"}."));

    /// <inheritdoc />
    public Task<MemoryReadLogPage> ListAsync(MemoryReadLogQuery query, CancellationToken ct) =>
        Task.FromResult(new MemoryReadLogPage([], null));
}
