using System.Text.Json;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Security.Audit;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// What a wake decision reads from the database, read in the decision's transaction: the targets' status, the fires and wakes
/// the guards count, and the last woke fire. The tick and the event bridge both build it, so both apply the same guards to the same counts.
/// </summary>
public sealed record RyuseiFireContext(
    IReadOnlyList<RyuseiFireTarget> Targets,
    int FiresInLast24Hours,
    DateTimeOffset? LastWokeAt,
    int WakesInLastHour);

/// <summary>Pure helpers shared by the tick, the event bridge and their stores.</summary>
public static class RyuseiFireSupport
{
    /// <summary>Maps an agent's <c>agent.state</c> to what a fire sees. An id with no row is missing.</summary>
    public static RyuseiFireTargetStatus TargetStatus(string? agentState) => agentState switch
    {
        null => RyuseiFireTargetStatus.Missing,
        "resting" => RyuseiFireTargetStatus.Resting,
        "retired" => RyuseiFireTargetStatus.Retired,
        _ => RyuseiFireTargetStatus.Wakeable,
    };

    /// <summary>Decodes a stored spec, or returns null when it does not decode. The caller decides what a bad spec means.</summary>
    public static RyuseiTriggerSpec? TryDecodeSpec(RyuseiTriggerRecord trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        try
        {
            return RyuseiSpecJson.Decode(trigger.Kind, trigger.SpecJson);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Outcome of <see cref="IRyuseiTriggerStore.CreateAsync"/>: the stored row, or the cap check that refused it.</summary>
public sealed record RyuseiCreateOutcome(RyuseiTriggerRecord? Stored, RyuseiCheck? CapsRefusal);

/// <summary>What a state change does to a locked trigger row. Built by the service (pure), applied by the store.</summary>
public sealed record RyuseiStateChangePlan
{
    public enum PlanKind
    {
        Refuse,
        InvalidState,
        Unchanged,
        Apply,
    }

    public required PlanKind Kind { get; init; }

    /// <summary>The refusing check, for <see cref="PlanKind.Refuse"/>.</summary>
    public RyuseiCheck? Check { get; init; }

    /// <summary>The message, for <see cref="PlanKind.InvalidState"/>.</summary>
    public string? Message { get; init; }

    /// <summary>The state to write, for <see cref="PlanKind.Apply"/>.</summary>
    public RyuseiTriggerState? Target { get; init; }

    /// <summary>The audit row written in the same transaction, for <see cref="PlanKind.Apply"/>.</summary>
    public AuditEntry? Audit { get; init; }

    public static RyuseiStateChangePlan Refuse(RyuseiCheck check) => new() { Kind = PlanKind.Refuse, Check = check };

    public static RyuseiStateChangePlan Invalid(string message) => new() { Kind = PlanKind.InvalidState, Message = message };

    public static RyuseiStateChangePlan NoChange() => new() { Kind = PlanKind.Unchanged };

    public static RyuseiStateChangePlan Apply(RyuseiTriggerState target, AuditEntry audit) =>
        new() { Kind = PlanKind.Apply, Target = target, Audit = audit };
}

public enum RyuseiStateChangeStatus
{
    NotFound,

    /// <summary>The plan refused. Nothing was written (the transaction was rolled back).</summary>
    Refused,

    InvalidState,

    /// <summary>Already in the requested state. Nothing was written.</summary>
    Unchanged,

    /// <summary>Another writer changed the trigger first. Nothing was written.</summary>
    Conflict,

    Applied,
}

/// <summary>Outcome of <see cref="IRyuseiTriggerStore.ChangeStateAsync"/>. <see cref="Record"/> is the row as read under the lock.</summary>
public sealed record RyuseiStateChangeOutcome(RyuseiStateChangeStatus Status, RyuseiTriggerRecord? Record, RyuseiStateChangePlan? Plan);

/// <summary>
/// The storage of <c>ryusei_trigger</c> (doc 38, Data model), shaped by its work: each write is one method that runs as one
/// transaction. Implemented by <c>Bazaar.RyuseiFuda.Postgres</c>.
/// </summary>
public interface IRyuseiTriggerStore
{
    /// <summary>
    /// Under a per-project advisory lock, counts the live triggers of each target, checks the cap with
    /// <see cref="RyuseiTriggerRules.CheckActiveCaps"/>, and when it passes inserts the trigger and appends <paramref name="audit"/>
    /// in the same transaction. A cap refusal writes nothing.
    /// </summary>
    Task<RyuseiCreateOutcome> CreateAsync(NewRyuseiTrigger trigger, int maxTriggersPerAgent, AuditEntry audit, CancellationToken ct);

    /// <summary>
    /// Locks the trigger row, asks <paramref name="plan"/> what to do with it, and applies the plan (version-checked update plus its
    /// audit row) in one transaction.
    /// </summary>
    Task<RyuseiStateChangeOutcome> ChangeStateAsync(Guid triggerId, Func<RyuseiTriggerRecord, RyuseiStateChangePlan> plan, CancellationToken ct);

    /// <summary>Every trigger that names an agent as a target, oldest first, whatever its state.</summary>
    Task<IReadOnlyList<RyuseiTriggerRecord>> ListByTargetAgentAsync(Guid agentId, CancellationToken ct);

    /// <summary>A project's triggers, optionally in one state, oldest first.</summary>
    Task<IReadOnlyList<RyuseiTriggerRecord>> ListByProjectAsync(Guid projectId, RyuseiTriggerState? state, CancellationToken ct);
}

/// <summary>The pure decisions a tick pass needs, supplied by <see cref="RyuseiTickService"/> to the store that holds the transaction.</summary>
public interface IRyuseiTickPolicy
{
    /// <summary>The zone that anchors an interval's wall-clock days.</summary>
    TimeZoneInfo ZoneOf(RyuseiTriggerRecord trigger);

    /// <summary>Decides one trigger, or null when it is not due.</summary>
    RyuseiFireDecision? Decide(RyuseiTickInput input, DateTimeOffset now);

    /// <summary>Posts the ping line of an attach or new_gc fire. Returns the posted line, or null and an error decision.</summary>
    Task<(RyuseiPingPosted? Ping, RyuseiFireDecision Decision)> PostPingAsync(RyuseiTriggerRecord trigger, RyuseiFireDecision decision, CancellationToken ct);
}

/// <summary>What one tick pass wrote and what must happen after its commit.</summary>
public sealed record RyuseiTickPassResult(
    int Written,
    IReadOnlyList<PsychWardAdmission> Admissions,
    IReadOnlyList<RyuseiObservatoryEvent> Observed);

/// <summary>The storage of the scheduler tick (doc 38, Firing). Implemented by <c>Bazaar.RyuseiFuda.Postgres</c>.</summary>
public interface IRyuseiTickStore
{
    /// <summary>
    /// One pass in one transaction: claims due triggers (<c>FOR UPDATE SKIP LOCKED</c>), expires or decides each with
    /// <paramref name="policy"/>, and writes the fire rows, trigger updates, guard events, fire audit and inbox items.
    /// </summary>
    Task<RyuseiTickPassResult> RunPassAsync(DateTimeOffset now, int batchSize, IRyuseiTickPolicy policy, CancellationToken ct);
}

/// <summary>What one event did, plus what must happen after the commit.</summary>
public sealed record RyuseiEventApplyResult(
    RyuseiBridgeResult Counts,
    IReadOnlyList<PsychWardAdmission> Admissions,
    IReadOnlyList<RyuseiObservatoryEvent> Observed);

/// <summary>The storage of the event bridge (doc 38, WP-R6). Implemented by <c>Bazaar.RyuseiFuda.Postgres</c>.</summary>
public interface IRyuseiEventStore
{
    /// <summary>
    /// In one transaction: locks the active event and watcher triggers that could match <paramref name="evt"/>, applies the
    /// predicate and the event rules, and writes the fires, arms and expiries.
    /// </summary>
    Task<RyuseiEventApplyResult> ApplyAsync(RyuseiEventEnvelope evt, DateTimeOffset now, RyuseiLimits limits, CancellationToken ct);
}

/// <summary>A <c>gc_event</c> row as the listener needs it.</summary>
public sealed record RyuseiGcEventRow(long Seq, string Kind, string AuthorKind, Guid AuthorId);

/// <summary>A task event with its card's project, as the listener needs it.</summary>
public sealed record RyuseiTaskEventRow(string Kind, Guid TaskId, Guid ProjectId, string Payload);

/// <summary>The reads and the <c>LISTEN</c> connection behind <see cref="RyuseiEventListener"/>. Implemented by <c>Bazaar.RyuseiFuda.Postgres</c>.</summary>
public interface IRyuseiEventSource
{
    /// <summary>The <c>gc_event</c> rows of a GC with <c>afterSeq &lt; seq &lt;= throughSeq</c>, in seq order.</summary>
    Task<IReadOnlyList<RyuseiGcEventRow>> ReadGcEventsAsync(Guid gcId, long afterSeq, long throughSeq, CancellationToken ct);

    /// <summary>The head seq of each GC that exists.</summary>
    Task<IReadOnlyDictionary<Guid, long>> ReadGcHeadsAsync(Guid[] gcIds, CancellationToken ct);

    /// <summary>One task event by seq, or null when it is gone.</summary>
    Task<RyuseiTaskEventRow?> ReadTaskEventAsync(long seq, CancellationToken ct);

    /// <summary>
    /// Holds a <c>LISTEN</c> connection on <paramref name="channel"/> until <paramref name="ct"/> is cancelled, passing each
    /// notification payload to <paramref name="onNotification"/>. A lost connection is reported to <paramref name="onConnectionLost"/>
    /// and reopened with backoff from <paramref name="options"/>.
    /// </summary>
    Task ListenAsync(
        string channel,
        Action<string> onNotification,
        Action<TimeSpan, Exception> onConnectionLost,
        GcListenerOptions options,
        TimeProvider time,
        CancellationToken ct);
}
