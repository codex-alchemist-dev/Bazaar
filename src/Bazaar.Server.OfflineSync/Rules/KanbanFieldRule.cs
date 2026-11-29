using Bazaar.OfflineSync;

namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>
/// Merge rule for Kanban field writes (doc 56 section 5, item 3). A write applies only when the server
/// field version equals its base version. Otherwise it is a conflict and opens a review item. Status
/// writes also pass through <see cref="ITransitionChecker"/>. Blocked is never merged; the checker
/// decides it after the merge.
/// </summary>
public sealed class KanbanFieldRule : IOfflineMergeRule
{
    /// <summary>The field name that goes through transition rules.</summary>
    public const string StatusField = "status";

    private readonly IKanbanFieldState _state;
    private readonly ITransitionChecker _transitions;
    private readonly IReviewSink _review;

    /// <summary>Creates the rule.</summary>
    /// <param name="state">The field state.</param>
    /// <param name="transitions">Checks status transitions.</param>
    /// <param name="review">Receives conflict review items.</param>
    public KanbanFieldRule(IKanbanFieldState state, ITransitionChecker transitions, IReviewSink review)
    {
        _state = state;
        _transitions = transitions;
        _review = review;
    }

    /// <inheritdoc />
    public OfflineDataClass DataClass => OfflineDataClass.KanbanField;

    /// <inheritdoc />
    public async ValueTask<OfflineWriteOutcome> MergeAsync(OfflineWrite write, CancellationToken cancellationToken)
    {
        var payload = RulePayloadCodec.ReadKanbanField(write.Payload);
        if (payload is null || string.IsNullOrWhiteSpace(payload.Field))
        {
            return RuleOutcomes.Rejected(write.WriteId, "Payload is not a Kanban field write.");
        }

        if (!await _state.TryClaimWriteAsync(write.WriteId, cancellationToken))
        {
            return RuleOutcomes.Duplicate(write.WriteId);
        }

        var baseVersion = RuleVersions.Parse(write.BaseVersion);
        if (baseVersion is null)
        {
            return RuleOutcomes.Rejected(write.WriteId, "Field writes must name a numeric base version.");
        }

        var current = await _state.GetFieldAsync(write.Target, payload.Field, cancellationToken);
        if (current.Version != baseVersion.Value)
        {
            return await ConflictAsync(write, RuleVersions.Format(current.Version), "Field changed since the base version.", cancellationToken);
        }

        if (payload.Field == StatusField)
        {
            var decision = await _transitions.CheckAsync(write.Target, current.Value, payload.Value, cancellationToken);
            if (!decision.Allowed)
            {
                return RuleOutcomes.Rejected(write.WriteId, decision.Reason ?? "Status transition is not allowed.");
            }
        }

        if (!await _state.TryReplaceFieldAsync(write.Target, payload.Field, current.Version, payload.Value, cancellationToken))
        {
            var latest = await _state.GetFieldAsync(write.Target, payload.Field, cancellationToken);
            return await ConflictAsync(write, RuleVersions.Format(latest.Version), "Field changed during the merge.", cancellationToken);
        }

        return RuleOutcomes.Applied(write.WriteId, RuleVersions.Format(current.Version + 1));
    }

    private async ValueTask<OfflineWriteOutcome> ConflictAsync(OfflineWrite write, string serverVersion, string reason, CancellationToken cancellationToken)
    {
        await _review.OpenAsync(new ReviewItem("kanban-field-conflict", write.Target, write.WriteId, write.BaseVersion, serverVersion, reason), cancellationToken);
        return new OfflineWriteOutcome(write.WriteId, OfflineOutcomeKind.Conflict, serverVersion, reason);
    }
}

/// <summary>In-memory <see cref="IKanbanFieldState"/> for tests and single-process use. Thread safe.</summary>
public sealed class InMemoryKanbanFieldState : IKanbanFieldState
{
    private readonly Lock _gate = new();
    private readonly HashSet<Guid> _claimed = [];
    private readonly Dictionary<(string TaskId, string Field), KanbanFieldSnapshot> _fields = [];

    /// <inheritdoc />
    public ValueTask<bool> TryClaimWriteAsync(Guid writeId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_claimed.Add(writeId));
        }
    }

    /// <inheritdoc />
    public ValueTask<KanbanFieldSnapshot> GetFieldAsync(string taskId, string field, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_fields.TryGetValue((taskId, field), out var snapshot) ? snapshot : new KanbanFieldSnapshot(null, 0));
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> TryReplaceFieldAsync(string taskId, string field, long expectedVersion, string value, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var current = _fields.TryGetValue((taskId, field), out var snapshot) ? snapshot : new KanbanFieldSnapshot(null, 0);
            if (current.Version != expectedVersion)
            {
                return ValueTask.FromResult(false);
            }

            _fields[(taskId, field)] = new KanbanFieldSnapshot(value, expectedVersion + 1);
            return ValueTask.FromResult(true);
        }
    }
}
