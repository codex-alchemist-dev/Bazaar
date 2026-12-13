using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>Outcome class of a trigger service call.</summary>
public enum RyuseiTriggerStatus
{
    Ok,

    /// <summary>A rule or authority check refused the action. <see cref="RyuseiTriggerResult.Refusal"/> says which.</summary>
    Refused,

    NotFound,

    /// <summary>The trigger is in a state the action does not apply to, for example cancelling a fired trigger.</summary>
    InvalidState,

    /// <summary>Another writer changed the trigger first. Nothing was written.</summary>
    Conflict,
}

/// <summary>Result of a trigger service call. <see cref="TriggerId"/> and <see cref="Version"/> are set when the call succeeded.</summary>
public sealed record RyuseiTriggerResult(
    RyuseiTriggerStatus Status,
    Guid? TriggerId,
    long? Version,
    RyuseiRefusal Refusal,
    string Message)
{
    public bool IsOk => Status == RyuseiTriggerStatus.Ok;

    public static RyuseiTriggerResult Ok(Guid triggerId, long version) =>
        new(RyuseiTriggerStatus.Ok, triggerId, version, RyuseiRefusal.None, string.Empty);

    public static RyuseiTriggerResult Refused(RyuseiRefusal refusal, string message) =>
        new(RyuseiTriggerStatus.Refused, null, null, refusal, message);

    public static RyuseiTriggerResult Other(RyuseiTriggerStatus status, string message) =>
        new(status, null, null, RyuseiRefusal.None, message);
}

/// <summary>
/// The only writer of <c>ryusei_trigger</c> state (doc 38, Data model and Authority). Each change runs in one transaction
/// (<see cref="IRyuseiTriggerStore"/>) with one audit row written in it. Refusals are audited too, on their own.
/// </summary>
/// <remarks>
/// Creation takes a transaction-scoped advisory lock keyed on the project (in the store), so two creations in one project cannot
/// both pass the active-trigger cap. Checks that need no database (shape, ping, chain depth, spec, authority) run before the store
/// is called, so a refused request never opens a transaction.
/// </remarks>
public sealed class RyuseiTriggerService
{
    private readonly IRyuseiTriggerStore _store;
    private readonly IAuditLog _audit;
    private readonly IRyuseiLimitsSource _limits;
    private readonly IRyuseiObservatory _observatory;

    /// <param name="audit">The audit log for refusals. State-change audit rows are written by the store in the change's transaction.</param>
    /// <param name="limits">The caps each create reads (doc 38, Settings). Null uses the shipped defaults, never no guards.</param>
    /// <param name="observatory">The Observatory sink (doc 23). Null emits nothing. Events go out only after a commit.</param>
    public RyuseiTriggerService(
        IRyuseiTriggerStore store,
        IAuditLog audit,
        IRyuseiLimitsSource? limits = null,
        IRyuseiObservatory? observatory = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(audit);
        _store = store;
        _audit = audit;
        _limits = limits ?? new FixedRyuseiLimitsSource(new RyuseiLimits());
        _observatory = observatory ?? NullRyuseiObservatory.Instance;
    }

    /// <summary>
    /// Creates a trigger. <paramref name="targets"/> carries each target's project and active flag as the caller resolved
    /// them. <paramref name="zone"/> is the first target's wall-clock zone for an interval (null means UTC).
    /// <paramref name="coworker"/> is the <c>ryusei.coworker_triggers</c> value.
    /// </summary>
    public async Task<RyuseiTriggerResult> CreateAsync(
        RyuseiActor creator,
        Guid projectId,
        IReadOnlyList<RyuseiTargetInfo> targets,
        RyuseiTriggerKind kind,
        RyuseiTriggerSpec spec,
        string purpose,
        Guid? taskId,
        Guid? attachGcId,
        RyuseiPingMode pingMode,
        int chainDepth,
        DateTimeOffset now,
        TimeZoneInfo? zone = null,
        RyuseiCoworkerTriggers coworker = RyuseiCoworkerTriggers.Allowed,
        IReadOnlyList<RyuseiTargetInfo>? members = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(spec);

        var limits = await _limits.GetAsync(ct).ConfigureAwait(false);
        var request = new RyuseiCreateRequest(creator, projectId, targets, kind, spec, purpose, attachGcId, pingMode, chainDepth, coworker);
        var check = RyuseiTriggerRules.CheckCreate(request, limits);
        if (!check.IsAllowed)
        {
            return await RefuseCreateAsync(creator, projectId, kind, check, now, ct).ConfigureAwait(false);
        }

        // Member agents (new_gc only) join the GC without a ping: the same authority as a target applies, the fan-out cap does not.
        var memberIds = (members ?? []).Select(m => m.AgentId).Except(targets.Select(t => t.AgentId)).Distinct().ToArray();
        if (memberIds.Length > 0)
        {
            var memberCheck = pingMode != RyuseiPingMode.NewGc
                ? RyuseiCheck.Refuse(RyuseiRefusal.PingModeMismatch, "Member agents need ping mode new_gc.")
                : RyuseiAuthority.CheckCreation(creator, projectId, members!, coworker);
            if (!memberCheck.IsAllowed)
            {
                return await RefuseCreateAsync(creator, projectId, kind, memberCheck, now, ct).ConfigureAwait(false);
            }
        }

        var agentIds = targets.Select(t => t.AgentId).ToArray();
        var (nextFireAt, maxFires, expiresAt) = Schedule(spec, now, zone, limits);
        var triggerId = Guid.CreateVersion7();
        var newTrigger = new NewRyuseiTrigger(
            triggerId,
            projectId,
            creator.Id,
            kind,
            agentIds,
            purpose,
            RyuseiSpecJson.Encode(spec),
            taskId,
            attachGcId,
            pingMode,
            nextFireAt,
            maxFires,
            expiresAt,
            chainDepth,
            memberIds);

        // The audit payload and the Observatory event share one set of fields: ids, kind and a purpose hash, never the text.
        var created = RyuseiObservatoryEvents.CreatedFields(triggerId, projectId, kind, agentIds, pingMode, chainDepth, purpose);
        var audit = new AuditEntry(now, creator.ToAuditText(), "ryusei.trigger.created", created.ToJsonString());
        var outcome = await _store.CreateAsync(newTrigger, limits.MaxTriggersPerAgent, audit, ct).ConfigureAwait(false);
        if (outcome.CapsRefusal is { } caps)
        {
            return await RefuseCreateAsync(creator, projectId, kind, caps, now, ct).ConfigureAwait(false);
        }

        await RyuseiObservatoryEvents.EmitAsync(_observatory, [RyuseiObservatoryEvents.Created(created, now)], ct).ConfigureAwait(false);
        return RyuseiTriggerResult.Ok(triggerId, outcome.Stored!.Version);
    }

    /// <summary>Pauses a trigger. The owner or a target agent may pause it, and a target is never refused.</summary>
    public Task<RyuseiTriggerResult> PauseAsync(RyuseiActor actor, Guid triggerId, DateTimeOffset now, CancellationToken ct = default) =>
        ChangeStateAsync(actor, triggerId, RyuseiChange.Pause, now, ct);

    /// <summary>Resumes a paused trigger. The owner or a target agent may resume it.</summary>
    public Task<RyuseiTriggerResult> ResumeAsync(RyuseiActor actor, Guid triggerId, DateTimeOffset now, CancellationToken ct = default) =>
        ChangeStateAsync(actor, triggerId, RyuseiChange.Resume, now, ct);

    /// <summary>Cancels a trigger. The creator or the owner may cancel it.</summary>
    public Task<RyuseiTriggerResult> CancelAsync(RyuseiActor actor, Guid triggerId, DateTimeOffset now, CancellationToken ct = default) =>
        ChangeStateAsync(actor, triggerId, RyuseiChange.Cancel, now, ct);

    /// <summary>
    /// Lists the triggers that name <paramref name="agentId"/> as a target, oldest first, optionally in one state, at most
    /// <paramref name="limit"/> rows. This is a read: it writes no audit row and applies no authority rule, because a target
    /// may always see the triggers that name it (doc 38, coworker triggers). The filter runs after the target query, so a
    /// very busy agent reads more rows than the page keeps.
    /// </summary>
    public async Task<IReadOnlyList<RyuseiTriggerRecord>> ListForTargetAsync(
        Guid agentId,
        RyuseiTriggerState? state,
        int limit,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var all = await _store.ListByTargetAgentAsync(agentId, ct).ConfigureAwait(false);
        return all.Where(t => state is null || t.State == state.Value).Take(limit).ToList();
    }

    private enum RyuseiChange
    {
        Pause,
        Resume,
        Cancel,
    }

    private async Task<RyuseiTriggerResult> ChangeStateAsync(
        RyuseiActor actor,
        Guid triggerId,
        RyuseiChange change,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var outcome = await _store.ChangeStateAsync(triggerId, row => Plan(actor, row, change, now), ct).ConfigureAwait(false);
        var record = outcome.Record;
        switch (outcome.Status)
        {
            case RyuseiStateChangeStatus.NotFound:
                return RyuseiTriggerResult.Other(RyuseiTriggerStatus.NotFound, $"No trigger {triggerId:D}.");
            case RyuseiStateChangeStatus.Refused:
                var check = outcome.Plan!.Check!;
                await AuditAsync(actor, "ryusei.trigger.refused", now, RefusedPayload(record!.ProjectId, change.ToString(), check), ct).ConfigureAwait(false);
                return RyuseiTriggerResult.Refused(check.Refusal, check.Message);
            case RyuseiStateChangeStatus.InvalidState:
                return RyuseiTriggerResult.Other(RyuseiTriggerStatus.InvalidState, outcome.Plan!.Message!);
            case RyuseiStateChangeStatus.Unchanged:
                // Already in the requested state. Nothing changes and nothing is audited.
                return RyuseiTriggerResult.Ok(triggerId, record!.Version);
            case RyuseiStateChangeStatus.Conflict:
                return RyuseiTriggerResult.Other(RyuseiTriggerStatus.Conflict, "The trigger changed while this request was running. Nothing was written.");
            default:
                var target = outcome.Plan!.Target!.Value;
                var fields = RyuseiObservatoryEvents.StateChangedFields(triggerId, record!.ProjectId, record.State, target);
                var evt = new RyuseiObservatoryEvent(RyuseiObservatoryEvents.NameForStateChange(target), now, fields);
                await RyuseiObservatoryEvents.EmitAsync(_observatory, [evt], ct).ConfigureAwait(false);
                return RyuseiTriggerResult.Ok(triggerId, record.Version + 1);
        }
    }

    /// <summary>What to do with the locked row: refuse, report an invalid state, do nothing, or move it and audit the move.</summary>
    private static RyuseiStateChangePlan Plan(RyuseiActor actor, RyuseiTriggerRecord record, RyuseiChange change, DateTimeOffset now)
    {
        var check = change == RyuseiChange.Cancel
            ? RyuseiAuthority.CheckCancel(actor, record.CreatedBy)
            : RyuseiAuthority.CheckPauseOrResume(actor, record.TargetAgentIds);
        if (check.IsAllowed)
        {
            check = RyuseiAuthority.CheckStanding(actor, record.Purpose, change == RyuseiChange.Resume);
        }

        if (!check.IsAllowed)
        {
            return RyuseiStateChangePlan.Refuse(check);
        }

        var target = NextState(record.State, change);
        if (target is null)
        {
            return RyuseiStateChangePlan.Invalid(
                $"The trigger is {RyuseiText.ToSql(record.State)}, so it cannot be {change.ToString().ToLowerInvariant()}d.");
        }

        if (target == record.State)
        {
            return RyuseiStateChangePlan.NoChange();
        }

        var fields = RyuseiObservatoryEvents.StateChangedFields(record.TriggerId, record.ProjectId, record.State, target.Value);
        return RyuseiStateChangePlan.Apply(
            target.Value,
            new AuditEntry(now, actor.ToAuditText(), $"ryusei.trigger.{ChangeVerb(change)}", fields.ToJsonString()));
    }

    /// <summary>The state after a change, or null when the change does not apply. A change to the current state is a no-op.</summary>
    private static RyuseiTriggerState? NextState(RyuseiTriggerState state, RyuseiChange change) => (change, state) switch
    {
        (RyuseiChange.Pause, RyuseiTriggerState.Active) => RyuseiTriggerState.Paused,
        (RyuseiChange.Pause, RyuseiTriggerState.Paused) => RyuseiTriggerState.Paused,
        (RyuseiChange.Resume, RyuseiTriggerState.Paused) => RyuseiTriggerState.Active,
        (RyuseiChange.Resume, RyuseiTriggerState.Active) => RyuseiTriggerState.Active,
        (RyuseiChange.Cancel, RyuseiTriggerState.Active or RyuseiTriggerState.Paused) => RyuseiTriggerState.Cancelled,
        (RyuseiChange.Cancel, RyuseiTriggerState.Cancelled) => RyuseiTriggerState.Cancelled,
        _ => null,
    };

    private static string ChangeVerb(RyuseiChange change) => change switch
    {
        RyuseiChange.Pause => "paused",
        RyuseiChange.Resume => "resumed",
        _ => "cancelled",
    };

    /// <summary>
    /// The first <c>next_fire_at</c>, <c>max_fires</c> and <c>expires_at</c> for a new row. A timer keeps its instant, which
    /// may already be past (it is then due at once). An interval is due now when its first occurrence has passed, and
    /// otherwise at its anchor. A watcher is idle at creation and stores null: an event match arms it with a debounce deadline
    /// (WP-R6). An event has no time-based fire, so it stores null.
    /// </summary>
    private static (DateTimeOffset? NextFireAt, long? MaxFires, DateTimeOffset? ExpiresAt) Schedule(
        RyuseiTriggerSpec spec,
        DateTimeOffset now,
        TimeZoneInfo? zone,
        RyuseiLimits limits) =>
        spec switch
        {
            RyuseiTimerTriggerSpec timer => (timer.FireAt, null, null),
            RyuseiIntervalTriggerSpec interval => (IntervalFirst(interval, now, zone, limits), null, null),
            RyuseiWatcherTriggerSpec watcher => ((DateTimeOffset?)null, watcher.MaxFires, watcher.ExpiresAt),
            _ => (null, null, null),
        };

    private static DateTimeOffset IntervalFirst(RyuseiIntervalTriggerSpec interval, DateTimeOffset now, TimeZoneInfo? zone, RyuseiLimits limits)
    {
        var schedule = RyuseiSchedule.NextFire(interval, now, zone ?? TimeZoneInfo.Utc, limits.MinInterval);
        return schedule.IsDue ? now : schedule.NextRunAt;
    }

    private async Task<RyuseiTriggerResult> RefuseCreateAsync(
        RyuseiActor creator,
        Guid projectId,
        RyuseiTriggerKind kind,
        RyuseiCheck check,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var payload = RefusedPayload(projectId, RyuseiText.ToSql(kind), check);
        await AuditAsync(creator, "ryusei.trigger.refused", now, payload, ct).ConfigureAwait(false);
        return RyuseiTriggerResult.Refused(check.Refusal, check.Message);
    }

    private static JsonObject RefusedPayload(Guid projectId, string what, RyuseiCheck check) => new()
    {
        ["projectId"] = projectId.ToString("D"),
        ["what"] = what,
        ["refusal"] = check.Refusal.ToString(),
        ["message"] = check.Message,
    };

    /// <summary>Audits a refusal. A refusal changes no state, so it is appended on its own, outside any transaction.</summary>
    private Task AuditAsync(RyuseiActor actor, string kind, DateTimeOffset now, JsonObject payload, CancellationToken ct) =>
        _audit.AppendAsync(new AuditEntry(now, actor.ToAuditText(), kind, payload.ToJsonString()), ct);
}
