using Npgsql;

namespace Bazaar.Server.AuditAnomaly.Postgres;

/// <summary>
/// <see cref="IContainmentStore"/> over <c>containment</c> (migration <c>audit_anomaly/0001</c>, doc 48 section 5.6). A containment
/// survives a restart, so an undo inside its window still finds the record.
/// </summary>
public sealed class PostgresContainmentStore(NpgsqlDataSource dataSource) : IContainmentStore
{
    public async Task SaveAsync(ContainmentRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO containment (id, target_scope, target_id, actions, reason, applied_by, applied_at, undoable_until, state) " +
            "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9) " +
            "ON CONFLICT (id) DO UPDATE SET state = EXCLUDED.state");
        cmd.Parameters.AddWithValue(record.Id);
        cmd.Parameters.AddWithValue(Scope(record.Target.Scope));
        cmd.Parameters.AddWithValue((object?)record.Target.Id ?? DBNull.Value);
        cmd.Parameters.AddWithValue((int)record.Actions);
        cmd.Parameters.AddWithValue(record.Reason);
        cmd.Parameters.AddWithValue(record.AppliedBy);
        cmd.Parameters.AddWithValue(record.AppliedAt);
        cmd.Parameters.AddWithValue(record.UndoableUntil);
        cmd.Parameters.AddWithValue(record.State == ContainmentState.Undone ? "undone" : "in_force");
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<ContainmentRecord?> FindAsync(Guid id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT target_scope, target_id, actions, reason, applied_by, applied_at, undoable_until, state FROM containment WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;

        return new ContainmentRecord(
            id,
            new ContainmentTarget(ParseScope(reader.GetString(0)), reader.IsDBNull(1) ? null : reader.GetString(1)),
            (ContainmentActions)reader.GetInt32(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetFieldValue<DateTimeOffset>(5),
            reader.GetFieldValue<DateTimeOffset>(6),
            reader.GetString(7) == "undone" ? ContainmentState.Undone : ContainmentState.InForce);
    }

    private static string Scope(ContainmentScope scope) => scope switch
    {
        ContainmentScope.Agent => "agent",
        ContainmentScope.Session => "session",
        ContainmentScope.Global => "global",
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    private static ContainmentScope ParseScope(string value) => value switch
    {
        "agent" => ContainmentScope.Agent,
        "session" => ContainmentScope.Session,
        "global" => ContainmentScope.Global,
        _ => throw new InvalidOperationException("Unknown containment scope in the database."),
    };
}
