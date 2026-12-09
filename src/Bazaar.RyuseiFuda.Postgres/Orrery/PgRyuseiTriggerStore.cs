using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Security.Audit;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// The Postgres <see cref="IRyuseiTriggerStore"/> (doc 38, Data model). Creation takes a transaction-scoped advisory lock keyed on
/// the project, so two creations in one project cannot both pass the active-trigger cap. A state change locks the row, applies the
/// plan the service built, and writes its audit row in the same transaction.
/// </summary>
public sealed class PgRyuseiTriggerStore : IRyuseiTriggerStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly RyuseiTriggerRepository _triggers;
    private readonly ITransactionalAuditLog? _audit;

    /// <param name="dataSource">The database.</param>
    /// <param name="sealer">Seals and opens the trigger spec (doc 63 section 9).</param>
    /// <param name="audit">The audit log that takes rows inside the change's transaction. Null builds a read-only store: writes throw.</param>
    public PgRyuseiTriggerStore(NpgsqlDataSource dataSource, IColumnSealer sealer, ITransactionalAuditLog? audit = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _audit = audit;
        _triggers = new RyuseiTriggerRepository(dataSource, sealer);
    }

    private ITransactionalAuditLog Audit =>
        _audit ?? throw new InvalidOperationException("This trigger store was built without an audit log, so it cannot write.");

    /// <inheritdoc />
    public async Task<RyuseiCreateOutcome> CreateAsync(NewRyuseiTrigger trigger, int maxTriggersPerAgent, AuditEntry audit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(audit);
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", conn, tx))
        {
            lockCmd.Parameters.AddWithValue("key", $"ryusei-trigger:{trigger.ProjectId:D}");
            await lockCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        var live = await _triggers.CountLiveByTargetAsync(tx, trigger.TargetAgentIds, ct).ConfigureAwait(false);
        var caps = RyuseiTriggerRules.CheckActiveCaps(trigger.TargetAgentIds, live, maxTriggersPerAgent);
        if (!caps.IsAllowed)
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            return new RyuseiCreateOutcome(null, caps);
        }

        var stored = await _triggers.InsertAsync(tx, trigger, ct).ConfigureAwait(false);
        await Audit.AppendInTransactionAsync(conn, tx, audit, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new RyuseiCreateOutcome(stored, null);
    }

    /// <inheritdoc />
    public async Task<RyuseiStateChangeOutcome> ChangeStateAsync(
        Guid triggerId, Func<RyuseiTriggerRecord, RyuseiStateChangePlan> plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var record = await _triggers.GetForUpdateAsync(tx, triggerId, ct).ConfigureAwait(false);
        if (record is null)
        {
            return new RyuseiStateChangeOutcome(RyuseiStateChangeStatus.NotFound, null, null);
        }

        var decided = plan(record);
        switch (decided.Kind)
        {
            case RyuseiStateChangePlan.PlanKind.Refuse:
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return new RyuseiStateChangeOutcome(RyuseiStateChangeStatus.Refused, record, decided);
            case RyuseiStateChangePlan.PlanKind.InvalidState:
                return new RyuseiStateChangeOutcome(RyuseiStateChangeStatus.InvalidState, record, decided);
            case RyuseiStateChangePlan.PlanKind.Unchanged:
                return new RyuseiStateChangeOutcome(RyuseiStateChangeStatus.Unchanged, record, decided);
        }

        var updated = await _triggers.UpdateAsync(tx, record with { State = decided.Target!.Value }, record.Version, ct).ConfigureAwait(false);
        if (!updated)
        {
            return new RyuseiStateChangeOutcome(RyuseiStateChangeStatus.Conflict, record, decided);
        }

        await Audit.AppendInTransactionAsync(conn, tx, decided.Audit!, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new RyuseiStateChangeOutcome(RyuseiStateChangeStatus.Applied, record, decided);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RyuseiTriggerRecord>> ListByTargetAgentAsync(Guid agentId, CancellationToken ct) =>
        _triggers.ListByTargetAgentAsync(agentId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<RyuseiTriggerRecord>> ListByProjectAsync(Guid projectId, RyuseiTriggerState? state, CancellationToken ct) =>
        _triggers.ListByProjectAsync(projectId, state, ct);
}
