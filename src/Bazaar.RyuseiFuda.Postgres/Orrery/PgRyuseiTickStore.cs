using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// The Postgres <see cref="IRyuseiTickStore"/> (doc 38, Layer 2 firing). One pass claims due triggers with
/// <c>FOR UPDATE SKIP LOCKED</c>, decides each with the service's <see cref="IRyuseiTickPolicy"/>, and in one transaction writes the
/// fire through <see cref="RyuseiFireWriter"/>: the <c>ryusei_fire</c> row, the trigger's runtime columns (version-checked) and one
/// inbox item per woken target.
/// </summary>
public sealed class PgRyuseiTickStore : IRyuseiTickStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly RyuseiTriggerRepository _triggers;
    private readonly RyuseiFireWriter _writer;

    /// <param name="sealer">Seals the trigger spec and the fire cause (doc 63 section 9).</param>
    /// <param name="audit">
    /// The fire audit log. A null audit log is allowed (for example, in tests that build the tick directly): the fire rows are still
    /// written, and the fire audit line is skipped.
    /// </param>
    public PgRyuseiTickStore(NpgsqlDataSource dataSource, IColumnSealer sealer, ITransactionalAuditLog? audit = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _triggers = new RyuseiTriggerRepository(dataSource, sealer);
        _writer = new RyuseiFireWriter(dataSource, sealer, audit);
    }

    /// <inheritdoc />
    public async Task<RyuseiTickPassResult> RunPassAsync(DateTimeOffset now, int batchSize, IRyuseiTickPolicy policy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(policy);
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var due = await _triggers.ClaimDueAsync(tx, now, batchSize, ct).ConfigureAwait(false);
        var written = 0;
        var admissions = new List<PsychWardAdmission>();
        var observed = new List<RyuseiObservatoryEvent>();
        foreach (var trigger in due)
        {
            if (await ProcessAsync(tx, policy, trigger, now, admissions, observed, ct).ConfigureAwait(false))
            {
                written++;
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new RyuseiTickPassResult(written, admissions, observed);
    }

    private async Task<bool> ProcessAsync(
        NpgsqlTransaction tx,
        IRyuseiTickPolicy policy,
        RyuseiTriggerRecord trigger,
        DateTimeOffset now,
        List<PsychWardAdmission> admissions,
        List<RyuseiObservatoryEvent> observed,
        CancellationToken ct)
    {
        if (RyuseiTickRules.IsExpiredWatcher(trigger, now))
        {
            // Expired before its armed fire: nothing fired, so there is no fire row.
            await _writer.ExpireAsync(tx, trigger, now, "watcher_past_expiry", ct).ConfigureAwait(false);
            return false;
        }

        RyuseiFireDecision? decision;
        var spec = RyuseiFireSupport.TryDecodeSpec(trigger);
        if (spec is null)
        {
            decision = RyuseiTickRules.Malformed(trigger, "The stored spec does not decode.");
        }
        else
        {
            var context = await RyuseiFireRepository.LoadContextAsync(tx, trigger, now, ct).ConfigureAwait(false);
            var input = new RyuseiTickInput(
                trigger,
                spec,
                policy.ZoneOf(trigger),
                context.Targets,
                context.FiresInLast24Hours,
                context.LastWokeAt,
                context.WakesInLastHour);
            decision = policy.Decide(input, now);
        }

        if (decision is null)
        {
            return false;
        }

        // An attach fire posts its system line first (WP-R7). The line is idempotent on (trigger, fire instant), so a retried
        // batch returns the same seq and the inbox keys stay stable.
        RyuseiPingPosted? ping = null;
        if (decision.Woke && trigger.PingMode != RyuseiPingMode.None)
        {
            (ping, decision) = await policy.PostPingAsync(trigger, decision, ct).ConfigureAwait(false);
        }

        var applied = await _writer.ApplyAsync(tx, trigger, decision, now, ping, observed, ct).ConfigureAwait(false);
        if (applied && decision.Trip is { } trip)
        {
            admissions.Add(new PsychWardAdmission(
                trigger.TriggerId,
                trip,
                RyuseiTickRules.GuardEventKind(trip),
                trigger.TargetAgentIds.ToArray()));
        }

        return applied;
    }
}
