using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Write;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// The RyuseiFuda scheduler tick (doc 38, Layer 2 firing, WP-R5 and WP-R6). One pass (<see cref="IRyuseiTickStore.RunPassAsync"/>)
/// claims due timer, interval and armed watcher triggers with <c>FOR UPDATE SKIP LOCKED</c>, decides each with
/// <see cref="RyuseiTickRules"/>, and in one transaction writes the fire: the <c>ryusei_fire</c> row, the trigger's runtime columns
/// (version-checked) and one inbox item per woken target. The inbox item's source key is the fire id (doc 06,
/// <c>(agent_id, source_key, kind)</c>), so a retried fire is a no-op.
/// </summary>
/// <remarks>
/// The tick enqueues wakes; it never starts a turn, so the normal wake priority and digest apply (doc 38). Triggers have no
/// authority of their own, so a fire writes no task state and no GC line here (WP-R7 adds the attach and new-GC pings). This class
/// holds the decisions that need no database (the rules, the zone, the ping post); the store holds the transaction.
/// </remarks>
public sealed class RyuseiTickService
{
    /// <summary>The most triggers one pass claims. A later pass takes the rest.</summary>
    public const int BatchSize = 100;

    private readonly IRyuseiTickStore _store;
    private readonly IRyuseiLimitsSource _limits;
    private readonly TimeProvider _time;
    private readonly Func<RyuseiTriggerRecord, TimeZoneInfo> _zoneOf;
    private readonly IGcLogWriter? _gcLog;
    private readonly IGcEnsurer? _gcCreate;
    private readonly IPsychWardAdmission _ward;
    private readonly IRyuseiObservatory _observatory;

    /// <param name="zoneOf">
    /// The zone that anchors an interval's wall-clock days. Null means UTC until doc 09 zones are stored (no table holds
    /// them yet).
    /// </param>
    /// <param name="ward">
    /// The Psych Ward hook for guard trips (doc 38). Null means <see cref="UnavailablePsychWardAdmission"/>. It is called after the
    /// tick's transaction commits, once per trip.
    /// </param>
    public RyuseiTickService(
        IRyuseiTickStore store,
        IRyuseiLimitsSource limits,
        TimeProvider time,
        Func<RyuseiTriggerRecord, TimeZoneInfo>? zoneOf = null,
        IGcLogWriter? gcLog = null,
        IGcEnsurer? gcCreate = null,
        IPsychWardAdmission? ward = null,
        IRyuseiObservatory? observatory = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(time);
        _store = store;
        _limits = limits;
        _time = time;
        _zoneOf = zoneOf ?? (_ => TimeZoneInfo.Utc);
        _gcLog = gcLog;
        _gcCreate = gcCreate;
        _ward = ward ?? new UnavailablePsychWardAdmission();
        _observatory = observatory ?? NullRyuseiObservatory.Instance;
    }

    /// <summary>Runs one pass and returns how many fire rows it wrote (woke, refused or skipped).</summary>
    public async Task<int> TickAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();

        // The caps are read once per pass, so every fire in the pass decides against the same values (doc 38, Settings).
        var limits = await _limits.GetAsync(ct).ConfigureAwait(false);
        var pass = await _store.RunPassAsync(now, BatchSize, new PassPolicy(this, limits), ct).ConfigureAwait(false);

        // The hook runs after commit: the trip and the pause are already durable, and a hook failure cannot roll them back.
        foreach (var admission in pass.Admissions)
        {
            await _ward.AdmitAsync(admission, ct).ConfigureAwait(false);
        }

        // The events describe committed fires only, so they go out after the commit (doc 38, Observability).
        await RyuseiObservatoryEvents.EmitAsync(_observatory, pass.Observed, ct).ConfigureAwait(false);
        return pass.Written;
    }

    private TimeZoneInfo ZoneOf(RyuseiTriggerRecord trigger) => _zoneOf(trigger);

    /// <summary>The policy one pass decides with: the caps that pass read, and this service's zone and ping rules.</summary>
    private sealed class PassPolicy(RyuseiTickService owner, RyuseiLimits limits) : IRyuseiTickPolicy
    {
        public TimeZoneInfo ZoneOf(RyuseiTriggerRecord trigger) => owner.ZoneOf(trigger);

        public RyuseiFireDecision? Decide(RyuseiTickInput input, DateTimeOffset now) =>
            RyuseiTickRules.Decide(input, now, limits);

        public Task<(RyuseiPingPosted? Ping, RyuseiFireDecision Decision)> PostPingAsync(
            RyuseiTriggerRecord trigger,
            RyuseiFireDecision decision,
            CancellationToken ct) =>
            owner.PostPingAsync(trigger, decision, ct);
    }

    /// <summary>
    /// Posts the ping line for an attach fire, or creates the GC and then posts its line for a new_gc fire. Returns the posted
    /// line, or null and an error decision when the GC cannot take it. An error decision wakes nobody, so the fire is recorded
    /// instead of poisoning the batch. A new GC is created in its own transaction first, so the line's GC exists when the line
    /// goes in. Both steps are idempotent on (trigger, fire instant).
    /// </summary>
    private async Task<(RyuseiPingPosted? Ping, RyuseiFireDecision Decision)> PostPingAsync(
        RyuseiTriggerRecord trigger,
        RyuseiFireDecision decision,
        CancellationToken ct)
    {
        if (_gcLog is null)
        {
            return (null, RyuseiTickRules.Malformed(trigger, "No GC log is installed, so the ping cannot be posted."));
        }

        Guid gcId;
        if (trigger.PingMode == RyuseiPingMode.Attach)
        {
            if (trigger.AttachGcId is not { } attachGc)
            {
                return (null, RyuseiTickRules.Malformed(trigger, "The attach ping has no attach GC."));
            }

            gcId = attachGc;
        }
        else
        {
            if (_gcCreate is null)
            {
                return (null, RyuseiTickRules.Malformed(trigger, "No GC creation service is installed, so the new GC cannot be made."));
            }

            gcId = GcCreationRules.DeterministicGcId($"ryusei-gc:{trigger.TriggerId:D}:{decision.ScheduledFor.ToUniversalTime():O}");
            var members = trigger.TargetAgentIds.Concat(trigger.MemberAgentIds ?? []).Append(trigger.CreatedBy).Distinct().ToArray();
            try
            {
                await _gcCreate.EnsureAsync(
                    new GcCreateRequest(gcId, $"RyuseiFuda: {trigger.Purpose}", trigger.CreatedBy, members),
                    ct).ConfigureAwait(false);
            }
            catch (GcCreateRefusedException)
            {
                return (null, RyuseiTickRules.Malformed(trigger, "The new GC was refused by its create rules."));
            }
        }

        try
        {
            var request = RyuseiPingLine.Build(trigger, gcId, decision.ScheduledFor, decision.WakeAgentIds);
            var result = await _gcLog.AppendAsync(request, ct).ConfigureAwait(false);
            return (new RyuseiPingPosted(result.GcId, result.Seq), decision);
        }
        catch (Exception ex) when (ex is GcNotFoundException or GcArchivedException)
        {
            return (null, RyuseiTickRules.Malformed(trigger, "The ping GC is missing or archived."));
        }
    }
}
