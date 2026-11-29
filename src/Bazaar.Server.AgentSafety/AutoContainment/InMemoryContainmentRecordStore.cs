namespace Bazaar.Server.AgentSafety.AutoContainment;

/// <summary>Record store held in process memory, for tests and single-process use. Thread-safe.</summary>
public sealed class InMemoryContainmentRecordStore : IContainmentRecordStore
{
    private readonly Lock _gate = new();
    private readonly List<ContainmentRecord> _records = [];

    /// <summary>Every record, oldest first.</summary>
    public IReadOnlyList<ContainmentRecord> Records
    {
        get
        {
            lock (_gate)
            {
                return _records.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public Task<bool> TryAddAsync(ContainmentRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (record.State == ContainmentRecordState.InForce
                && _records.Exists(r => r.AgentId == record.AgentId && r.State == ContainmentRecordState.InForce))
            {
                return Task.FromResult(false);
            }
            _records.Add(record);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<ContainmentRecord?> GetLatestAsync(string agentId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ContainmentRecord? latest = null;
            foreach (var r in _records)
            {
                if (r.AgentId == agentId && (latest is null || r.ContainedAt >= latest.ContainedAt))
                {
                    latest = r;
                }
            }
            return Task.FromResult(latest);
        }
    }

    /// <inheritdoc />
    public Task<bool> TryTransitionAsync(Guid id, ContainmentRecordState expected, ContainmentRecordState target, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var i = _records.FindIndex(r => r.Id == id && r.State == expected);
            if (i < 0)
            {
                return Task.FromResult(false);
            }
            _records[i] = _records[i] with { State = target };
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<int> ExpireDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var count = 0;
            for (var i = 0; i < _records.Count; i++)
            {
                if (_records[i].State == ContainmentRecordState.InForce && _records[i].UndoUntil <= now)
                {
                    _records[i] = _records[i] with { State = ContainmentRecordState.WindowExpired };
                    count++;
                }
            }
            return Task.FromResult(count);
        }
    }
}
