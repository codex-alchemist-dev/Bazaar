using Npgsql;

namespace Bazaar.Server.LoopGuard.Postgres;

/// <summary>Writes loop-guard trips to the <c>guard_event</c> table (docs/design/06 "Loop guards").</summary>
public sealed class PostgresGuardEventStore(NpgsqlDataSource dataSource) : IGuardEventStore
{
    private const string _insertSql = "INSERT INTO guard_event (gc_id, kind, counters) VALUES ($1, $2, $3::jsonb)";

    /// <inheritdoc />
    public async Task RecordAsync(Guid gcId, string kind, string countersJson, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(_insertSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = gcId == Guid.Empty ? null : gcId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = countersJson });
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
