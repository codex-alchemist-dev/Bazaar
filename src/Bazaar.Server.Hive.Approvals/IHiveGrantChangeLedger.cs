using System.Collections.Concurrent;
using Bazaar.Degradation;
using Bazaar.Server.Hive.Abstractions;

namespace Bazaar.Server.Hive.Approvals;

/// <summary>
/// Remembers which grant change each queued approval stands for. The approval row carries only a key and a summary, so the
/// change itself is kept here until the owner decides. A change that is not in the ledger is never applied.
/// </summary>
public interface IHiveGrantChangeLedger
{
    /// <summary>Records the change an approval stands for.</summary>
    Task AddAsync(Guid ticketId, HiveGrantChange change, CancellationToken ct);

    /// <summary>Every change still waiting for a decision.</summary>
    Task<IReadOnlyList<(Guid TicketId, HiveGrantChange Change)>> SnapshotAsync(CancellationToken ct);

    /// <summary>Forgets a ticket once it is decided or applied.</summary>
    Task RemoveAsync(Guid ticketId, CancellationToken ct);
}

/// <summary>
/// <see cref="IHiveGrantChangeLedger"/> for a host with no database. It remembers nothing: a change cannot be recorded
/// (<see cref="PartUnavailableException"/>), so an approval card is never filed for a change that could not be applied later.
/// </summary>
public sealed class UnavailableHiveGrantChangeLedger(DegradedPart part) : IHiveGrantChangeLedger
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task AddAsync(Guid ticketId, HiveGrantChange change, CancellationToken ct) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<(Guid TicketId, HiveGrantChange Change)>> SnapshotAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(Guid TicketId, HiveGrantChange Change)>>([]);

    /// <inheritdoc />
    public Task RemoveAsync(Guid ticketId, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// In-process ledger for tests. Not registered by any host composition (owner, 2026-12-06): a host with no database gets
/// <see cref="UnavailableHiveGrantChangeLedger"/> instead.
/// </summary>
public sealed class InMemoryHiveGrantChangeLedger : IHiveGrantChangeLedger
{
    private readonly ConcurrentDictionary<Guid, HiveGrantChange> _changes = new();

    /// <inheritdoc />
    public Task AddAsync(Guid ticketId, HiveGrantChange change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        _changes[ticketId] = change;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<(Guid TicketId, HiveGrantChange Change)>> SnapshotAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(Guid TicketId, HiveGrantChange Change)>>([.. _changes.Select(p => (p.Key, p.Value))]);

    /// <inheritdoc />
    public Task RemoveAsync(Guid ticketId, CancellationToken ct)
    {
        _changes.TryRemove(ticketId, out _);
        return Task.CompletedTask;
    }
}
