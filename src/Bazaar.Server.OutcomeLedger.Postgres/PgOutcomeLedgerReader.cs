using Bazaar.Server.OutcomeLedger.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.OutcomeLedger.Postgres;

/// <summary>Read-only counts over <c>outcome_event</c> and <c>outcome_attribution</c> (common/0013). No schema changes.</summary>
public sealed class PgOutcomeLedgerReader(NpgsqlDataSource dataSource) : IOutcomeLedgerReader
{
    internal const string Sql = """
        SELECT
            count(DISTINCT e.pr_ref) FILTER (WHERE e.kind = 'owner_accept'),
            count(DISTINCT e.pr_ref) FILTER (WHERE e.kind = 'owner_reject'),
            count(DISTINCT e.pr_ref) FILTER (WHERE e.kind = 'revert'),
            count(*) FILTER (WHERE e.kind = 'ci_first_run'),
            count(*) FILTER (WHERE e.kind = 'ci_first_run' AND e.x = 1)
        FROM outcome_event e
        WHERE e.occurred_at >= @from AND e.occurred_at < @until
          AND (@all OR EXISTS (SELECT 1 FROM outcome_attribution a WHERE a.outcome_id = e.id AND a.agent_id = ANY(@agents)))
        """;

    /// <inheritdoc />
    public async ValueTask<OutcomeCounts> CountsAsync(IReadOnlyList<string>? agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        var all = agentIds is null || agentIds.Count == 0;
        await using var cmd = dataSource.CreateCommand(Sql);
        cmd.Parameters.Add(new NpgsqlParameter<DateTime>("from", NpgsqlDbType.TimestampTz) { TypedValue = from.UtcDateTime });
        cmd.Parameters.Add(new NpgsqlParameter<DateTime>("until", NpgsqlDbType.TimestampTz) { TypedValue = until.UtcDateTime });
        cmd.Parameters.Add(new NpgsqlParameter<bool>("all", NpgsqlDbType.Boolean) { TypedValue = all });
        cmd.Parameters.Add(new NpgsqlParameter<string[]>("agents", NpgsqlDbType.Array | NpgsqlDbType.Text) { TypedValue = all ? [] : [.. agentIds!] });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return new OutcomeCounts(
            checked((int)reader.GetInt64(0)), checked((int)reader.GetInt64(1)), checked((int)reader.GetInt64(2)),
            checked((int)reader.GetInt64(3)), checked((int)reader.GetInt64(4)));
    }
}
