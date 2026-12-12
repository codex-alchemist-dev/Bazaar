namespace Bazaar.RyuseiFuda;

/// <summary>One resume wake the revive pass wrote: card, resume number, owner, the card's version at the time, and when.</summary>
public sealed record ReviveRecord(Guid TaskId, int N, Guid AgentId, long CardVersion, DateTimeOffset At);

/// <summary>
/// The durable record of resume wakes (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]). Every cap, the gap doubling and
/// the reassign timeout are computed from it, so they survive a restart and agree between servers.
/// </summary>
public interface IReviveLedger
{
    /// <summary>Every row of the given cards, oldest first.</summary>
    Task<IReadOnlyList<ReviveRecord>> ListForTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken ct);

    /// <summary>Every row written at or after <paramref name="since"/>, for the per-agent hourly cap.</summary>
    Task<IReadOnlyList<ReviveRecord>> ListSinceAsync(DateTimeOffset since, CancellationToken ct);

    /// <summary>Adds a row. False when <c>(task, n)</c> already exists, which means another pass took that number.</summary>
    Task<bool> TryAddAsync(ReviveRecord record, CancellationToken ct);
}

/// <summary>The in-memory <see cref="IReviveLedger"/>, used by tests and by a host with no database store.</summary>
public sealed class InMemoryReviveLedger : IReviveLedger
{
    private readonly object _gate = new();
    private readonly List<ReviveRecord> _rows = [];

    /// <inheritdoc />
    public Task<IReadOnlyList<ReviveRecord>> ListForTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<ReviveRecord>>([.. _rows.Where(r => taskIds.Contains(r.TaskId)).OrderBy(r => r.At)]);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ReviveRecord>> ListSinceAsync(DateTimeOffset since, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<ReviveRecord>>([.. _rows.Where(r => r.At >= since).OrderBy(r => r.At)]);
        }
    }

    /// <inheritdoc />
    public Task<bool> TryAddAsync(ReviveRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            if (_rows.Any(r => r.TaskId == record.TaskId && r.N == record.N))
            {
                return Task.FromResult(false);
            }

            _rows.Add(record);
            return Task.FromResult(true);
        }
    }
}
