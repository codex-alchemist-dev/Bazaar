using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;

namespace Bazaar.Testing.Kit;

/// <summary>
/// In-memory <see cref="ITurnStore"/>, <see cref="ITurnStepStore"/>, <see cref="ILeaseStore"/> and <see cref="IInboxStore"/> with
/// the semantics of the Postgres repositories that the conformance kit relies on. The lease expires on the clock passed in, which
/// the Postgres store takes from the database. Thread safe; one lock guards all four.
/// </summary>
public sealed class InMemoryAgentStores(TimeProvider? time = null) : IAgentStoreSet, ITurnStore, ITurnStepStore, ILeaseStore, IInboxStore
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<Guid, TurnRecord> _turns = [];
    private readonly Dictionary<Guid, List<TurnStepRecord>> _steps = [];
    private readonly Dictionary<Guid, LeaseRecord> _leases = [];
    private readonly List<InboxItem> _items = [];

    ITurnStore IAgentStoreSet.Turns => this;

    ITurnStepStore IAgentStoreSet.Steps => this;

    ILeaseStore IAgentStoreSet.Leases => this;

    IInboxStore IAgentStoreSet.Inbox => this;

    /// <inheritdoc />
    public Task<Guid> NewAgentAsync(CancellationToken cancellationToken) => Task.FromResult(Guid.CreateVersion7());

    // ---- ITurnStore ----

    /// <inheritdoc />
    public Task<Guid> StartAsync(TurnStart turn, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(turn);
        lock (_gate)
        {
            var id = Guid.CreateVersion7();
            _turns[id] = new TurnRecord(
                id, turn.AgentId, turn.SessionId, turn.Role, turn.ParentTurnId, turn.Depth, turn.WakeReason, TurnStatus.Running, _time.GetUtcNow(), null, turn.ManifestJson);
            return Task.FromResult(id);
        }
    }

    /// <inheritdoc />
    public Task<bool> EndAsync(Guid turnId, TurnStatus status, CancellationToken ct = default)
    {
        if (status == TurnStatus.Running)
            throw new ArgumentException("A turn ends in a final status, not Running.", nameof(status));
        lock (_gate)
        {
            if (!_turns.TryGetValue(turnId, out var turn) || turn.Status != TurnStatus.Running)
                return Task.FromResult(false);
            _turns[turnId] = turn with { Status = status, EndedAt = _time.GetUtcNow() };
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool> SetContextManifestAsync(Guid turnId, string manifestJson, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_turns.TryGetValue(turnId, out var turn) || turn.Status != TurnStatus.Running)
                return Task.FromResult(false);
            _turns[turnId] = turn with { ContextManifestJson = manifestJson };
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<TurnRecord?> GetAsync(Guid turnId, CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult(_turns.GetValueOrDefault(turnId));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TurnRecord>> ListRunningAsync(Guid agentId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyList<TurnRecord> running = _turns.Values
                .Where(t => t.AgentId == agentId && t.Status == TurnStatus.Running)
                .OrderBy(t => t.StartedAt).ThenBy(t => t.TurnId)
                .ToArray();
            return Task.FromResult(running);
        }
    }

    // ---- ITurnStepStore ----

    /// <inheritdoc />
    public Task<int> BeginAsync(Guid turnId, TurnStepKind kind, string requestHash, bool idempotent = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        lock (_gate)
        {
            if (!_turns.ContainsKey(turnId))
                throw new InvalidOperationException($"Turn '{turnId}' does not exist.");
            if (!_steps.TryGetValue(turnId, out var list))
                _steps[turnId] = list = [];
            var n = list.Count + 1;
            list.Add(new TurnStepRecord(turnId, n, kind, TurnStepStatus.Pending, requestHash, null, idempotent, _time.GetUtcNow(), null));
            return Task.FromResult(n);
        }
    }

    /// <inheritdoc />
    public Task<bool> CompleteAsync(Guid turnId, int n, string responseJson, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(responseJson);
        lock (_gate)
        {
            if (!TryPending(turnId, n, out var step))
                return Task.FromResult(false);
            Replace(step, step with { Status = TurnStepStatus.Completed, ResponseJson = responseJson, CompletedAt = _time.GetUtcNow() });
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool> MarkUnfinishedAsync(Guid turnId, int n, TurnStepStatus status, CancellationToken ct = default)
    {
        if (status is not (TurnStepStatus.Abandoned or TurnStepStatus.Unknown))
            throw new ArgumentException("Only abandoned or unknown can mark an unfinished step.", nameof(status));
        lock (_gate)
        {
            if (!TryPending(turnId, n, out var step))
                return Task.FromResult(false);
            Replace(step, step with { Status = status });
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<string?> FindAbandonedModelResponseAsync(Guid agentId, string requestHash, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        lock (_gate)
        {
            var found = AbandonedTurnSteps(agentId)
                .Where(s => s.Kind == TurnStepKind.Model && s.Status == TurnStepStatus.Completed && s.RequestHash == requestHash)
                .OrderByDescending(s => s.CompletedAt).ThenBy(s => s.TurnId).ThenBy(s => s.N)
                .FirstOrDefault();
            return Task.FromResult(found?.ResponseJson);
        }
    }

    /// <inheritdoc />
    public Task<TurnStepRecord?> FindAbandonedToolStepAsync(Guid agentId, string requestHash, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        lock (_gate)
        {
            var found = AbandonedTurnSteps(agentId)
                .Where(s => s.Kind == TurnStepKind.Tool && s.RequestHash == requestHash)
                .OrderByDescending(s => s.StartedAt).ThenBy(s => s.TurnId).ThenBy(s => s.N)
                .FirstOrDefault();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TurnStepRecord>> ListAsync(Guid turnId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyList<TurnStepRecord> steps = _steps.TryGetValue(turnId, out var list) ? list.OrderBy(s => s.N).ToArray() : [];
            return Task.FromResult(steps);
        }
    }

    private IEnumerable<TurnStepRecord> AbandonedTurnSteps(Guid agentId) =>
        _turns.Values
            .Where(t => t.AgentId == agentId && t.Status == TurnStatus.Abandoned)
            .SelectMany(t => _steps.TryGetValue(t.TurnId, out var list) ? list : []);

    private bool TryPending(Guid turnId, int n, out TurnStepRecord step)
    {
        step = _steps.TryGetValue(turnId, out var list) ? list.FirstOrDefault(s => s.N == n)! : null!;
        return step is { Status: TurnStepStatus.Pending };
    }

    private void Replace(TurnStepRecord old, TurnStepRecord updated)
    {
        var list = _steps[old.TurnId];
        list[list.IndexOf(old)] = updated;
    }

    // ---- ILeaseStore ----

    /// <inheritdoc />
    public Task<bool> TryAcquireAsync(Guid agentId, string holder, TimeSpan duration, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (_leases.TryGetValue(agentId, out var current) && current.ExpiresAt > now)
                return Task.FromResult(false);
            _leases[agentId] = new LeaseRecord(agentId, holder, now, now + duration);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool> RenewAsync(Guid agentId, string holder, TimeSpan duration, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (!_leases.TryGetValue(agentId, out var current) || current.Holder != holder || current.ExpiresAt <= now)
                return Task.FromResult(false);
            _leases[agentId] = current with { ExpiresAt = now + duration };
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool> ReleaseAsync(Guid agentId, string holder, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_leases.TryGetValue(agentId, out var current) || current.Holder != holder)
                return Task.FromResult(false);
            _leases.Remove(agentId);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    Task<LeaseRecord?> ILeaseStore.GetAsync(Guid agentId, CancellationToken ct)
    {
        lock (_gate)
            return Task.FromResult(_leases.GetValueOrDefault(agentId));
    }

    // ---- IInboxStore ----

    /// <inheritdoc />
    public Task<bool> EnqueueAsync(InboxEnqueue item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (_gate)
        {
            var duplicate = _items.Any(i =>
                i.AgentId == item.AgentId && i.Kind == item.Kind && i.GcId == item.GcId && i.GcSeq == item.GcSeq && i.SourceRef == item.SourceRef);
            if (duplicate)
                return Task.FromResult(false);
            _items.Add(new InboxItem(Guid.CreateVersion7(), item.AgentId, item.Kind, item.Priority, item.GcId, item.GcSeq, item.SourceRef, item.DueAt ?? _time.GetUtcNow()));
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult(Due(agentId).Take(limit).Select(i => i.ToRow()).ToArray() as IReadOnlyList<InboxRow>);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DueAgent>> PeekDueAgentsAsync(int limit, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            IReadOnlyList<DueAgent> agents = _items
                .Where(i => i.State == InboxState.Pending && i.DueAt <= now)
                .GroupBy(i => i.AgentId)
                .Select(g => new DueAgent(g.Key, g.Min(i => i.Priority), g.Min(i => i.DueAt)))
                .OrderBy(a => a.BestPriority).ThenBy(a => a.OldestDueAt)
                .Take(limit)
                .ToArray();
            return Task.FromResult(agents);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<InboxRow>> ClaimAsync(Guid agentId, string holder, int limit, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var claimed = Due(agentId).Take(limit).ToArray();
            foreach (var item in claimed)
                item.Claim(holder);
            return Task.FromResult(claimed.Select(i => i.ToRow()).ToArray() as IReadOnlyList<InboxRow>);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> ClaimByIdAsync(Guid agentId, string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var claimed = Due(agentId).Where(i => ids.Contains(i.Id)).ToArray();
            foreach (var item in claimed)
                item.Claim(holder);
            return Task.FromResult(claimed.Select(i => i.Id).ToArray() as IReadOnlyList<Guid>);
        }
    }

    /// <inheritdoc />
    public Task<int> CompleteAsync(string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var done = _items.Where(i => i.State == InboxState.Claimed && i.ClaimedBy == holder && ids.Contains(i.Id)).ToArray();
            foreach (var item in done)
                item.State = InboxState.Done;
            return Task.FromResult(done.Length);
        }
    }

    /// <inheritdoc />
    public Task<int> ReleaseAsync(string holder, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var released = _items.Where(i => i.State == InboxState.Claimed && i.ClaimedBy == holder).ToArray();
            foreach (var item in released)
            {
                item.State = InboxState.Pending;
                item.ClaimedBy = null;
            }

            return Task.FromResult(released.Length);
        }
    }

    /// <inheritdoc />
    public Task<int> CountAsync(Guid agentId, InboxState state, CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult(_items.Count(i => i.AgentId == agentId && i.State == state));
    }

    private IEnumerable<InboxItem> Due(Guid agentId)
    {
        var now = _time.GetUtcNow();
        return _items
            .Where(i => i.AgentId == agentId && i.State == InboxState.Pending && i.DueAt <= now)
            .OrderBy(i => i.Priority).ThenBy(i => i.DueAt).ThenBy(i => i.Id);
    }

    private sealed class InboxItem(Guid id, Guid agentId, string kind, short priority, Guid? gcId, long? gcSeq, string? sourceRef, DateTimeOffset dueAt)
    {
        public Guid Id { get; } = id;

        public Guid AgentId { get; } = agentId;

        public string Kind { get; } = kind;

        public short Priority { get; } = priority;

        public Guid? GcId { get; } = gcId;

        public long? GcSeq { get; } = gcSeq;

        public string? SourceRef { get; } = sourceRef;

        public DateTimeOffset DueAt { get; } = dueAt;

        public InboxState State { get; set; } = InboxState.Pending;

        public string? ClaimedBy { get; set; }

        public void Claim(string holder)
        {
            State = InboxState.Claimed;
            ClaimedBy = holder;
        }

        public InboxRow ToRow() => new(Id, Kind, Priority, GcId, GcSeq, SourceRef);
    }
}
