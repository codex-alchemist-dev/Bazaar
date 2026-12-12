using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Security.Audit;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// The Postgres <see cref="IRyuseiEventStore"/> (doc 38, WP-R6). For one event it locks the active event and watcher triggers that
/// could match (in one project, or every project for a GC-sourced event), applies the predicate, and writes the result in one
/// transaction. An event trigger fires on its first match through <see cref="RyuseiFireWriter"/>. A watcher is armed with its
/// debounce deadline, and the scheduler tick fires it when that deadline passes.
/// </summary>
public sealed class PgRyuseiEventStore : IRyuseiEventStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly RyuseiTriggerRepository _triggers;
    private readonly RyuseiFireWriter _writer;

    /// <param name="sealer">Seals the trigger spec and the fire cause (doc 63 section 9).</param>
    /// <param name="audit">The fire audit log (doc 38). Null skips the fire audit line only; the fire rows are still written.</param>
    public PgRyuseiEventStore(NpgsqlDataSource dataSource, IColumnSealer sealer, ITransactionalAuditLog? audit = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _triggers = new RyuseiTriggerRepository(dataSource, sealer);
        _writer = new RyuseiFireWriter(dataSource, sealer, audit);
    }

    /// <inheritdoc />
    public async Task<RyuseiEventApplyResult> ApplyAsync(RyuseiEventEnvelope evt, DateTimeOffset now, RyuseiLimits limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(limits);

        var fired = 0;
        var armed = 0;
        var expired = 0;
        var observed = new List<RyuseiObservatoryEvent>();
        var admissions = new List<PsychWardAdmission>();

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var candidates = await _triggers.LockEventCandidatesAsync(tx, evt.ProjectId, ct).ConfigureAwait(false);
        foreach (var trigger in candidates)
        {
            var spec = RyuseiFireSupport.TryDecodeSpec(trigger);
            var predicate = spec switch
            {
                RyuseiEventTriggerSpec e => e.Predicate,
                RyuseiWatcherTriggerSpec w => w.Predicate,
                _ => null,
            };

            // A spec that does not decode is skipped here. The tick pauses malformed triggers, so an event never repairs one.
            if (predicate is null
                || !RyuseiEventRules.IsInScope(predicate, evt)
                || !RyuseiPredicateMatcher.Matches(predicate, evt.ToMatchEvent()))
            {
                continue;
            }

            if (spec is RyuseiEventTriggerSpec)
            {
                var decision = await DecideEventAsync(tx, trigger, evt, now, limits, ct).ConfigureAwait(false);
                if (decision.Fire is { } fire)
                {
                    var applied = await _writer.ApplyAsync(tx, trigger, fire, now, observed: observed, ct: ct).ConfigureAwait(false);
                    if (applied && fire.Trip is { } trip)
                    {
                        admissions.Add(new PsychWardAdmission(
                            trigger.TriggerId,
                            trip,
                            RyuseiTickRules.GuardEventKind(trip),
                            trigger.TargetAgentIds.ToArray()));
                    }

                    fired++;
                }
                else
                {
                    await UpdateOrThrowAsync(tx, trigger with { State = decision.NextState, NextFireAt = decision.NextFireAt }, trigger.Version, ct).ConfigureAwait(false);

                    // Past its expiry, or every target is gone. Nothing fired, so the audit row is the only record of the change.
                    var reason = trigger.ExpiresAt is { } expiresAt && expiresAt <= now ? "expires_at_reached" : "targets_gone";
                    await _writer.AuditExpiryAsync(tx, trigger, reason, now, ct).ConfigureAwait(false);
                    expired++;
                }
            }
            else if (spec is RyuseiWatcherTriggerSpec watcher)
            {
                var match = RyuseiEventRules.MatchWatcher(trigger, watcher, now);
                if (!match.Changed)
                {
                    continue;
                }

                await UpdateOrThrowAsync(
                    tx,
                    trigger with { State = match.NextState, NextFireAt = match.NextFireAt },
                    trigger.Version,
                    ct).ConfigureAwait(false);
                if (match.NextState == RyuseiTriggerState.Expired)
                {
                    await _writer.AuditExpiryAsync(tx, trigger, "watcher_expired", now, ct).ConfigureAwait(false);
                    expired++;
                }
                else
                {
                    armed++;
                }
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new RyuseiEventApplyResult(new RyuseiBridgeResult(fired, armed, expired), admissions, observed);
    }

    private static async Task<RyuseiEventDecision> DecideEventAsync(
        NpgsqlTransaction tx,
        RyuseiTriggerRecord trigger,
        RyuseiEventEnvelope evt,
        DateTimeOffset now,
        RyuseiLimits limits,
        CancellationToken ct)
    {
        var context = await RyuseiFireRepository.LoadContextAsync(tx, trigger, now, ct).ConfigureAwait(false);
        return RyuseiEventRules.DecideEventMatch(trigger, context, now, evt.Kind, limits);
    }

    private async Task UpdateOrThrowAsync(NpgsqlTransaction tx, RyuseiTriggerRecord next, long expectedVersion, CancellationToken ct)
    {
        // The candidate rows are locked by this transaction, so the version check passes. A failure means the lock was lost.
        if (!await _triggers.UpdateAsync(tx, next, expectedVersion, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Trigger {next.TriggerId:D} changed under the row lock.");
        }
    }
}
