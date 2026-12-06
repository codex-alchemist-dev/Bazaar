using Cdax.Core;

namespace Bazaar.Server.SleepWake;

/// <summary>A test fake: no composition registers it. Schedule rows kept for this process session only; the durable store is the Postgres one.</summary>
public sealed class SessionSleepScheduleStore : ISleepScheduleStore
{
    private readonly object _gate = new();
    private readonly SortedDictionary<long, SleepScheduleEntry> _rows = [];
    private long _next;

    /// <inheritdoc />
    public ValueTask<SleepScheduleEntry> AddAsync(SleepScheduleEntry entry, CancellationToken ct)
    {
        lock (_gate)
        {
            var added = entry with { Id = ++_next };
            _rows[added.Id] = added;
            return ValueTask.FromResult(added);
        }
    }

    /// <inheritdoc />
    public ValueTask UpdateAsync(SleepScheduleEntry entry, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_rows.ContainsKey(entry.Id))
            {
                _rows[entry.Id] = entry;
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RemoveAsync(long id, CancellationToken ct)
    {
        lock (_gate)
        {
            _rows.Remove(id);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SleepScheduleEntry>> ListAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<SleepScheduleEntry>>([.. _rows.Values]);
        }
    }
}

/// <summary>A test fake: no composition registers it. Transition history kept for this process session only, bounded so a flapping service cannot grow it without limit.</summary>
public sealed class SessionSleepTransitionStore(int capacity = 2000) : ISleepTransitionStore
{
    private readonly object _gate = new();
    private readonly LinkedList<SleepTransition> _items = new();

    /// <inheritdoc />
    public ValueTask AppendAsync(SleepTransition transition, CancellationToken ct)
    {
        lock (_gate)
        {
            _items.AddFirst(transition);
            while (_items.Count > capacity)
            {
                _items.RemoveLast();
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SleepTransition>> RecentAsync(string serviceId, int count, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<SleepTransition>>(
                [.. _items.Where(t => string.Equals(t.ServiceId, serviceId, StringComparison.Ordinal)).Take(count)]);
        }
    }
}
