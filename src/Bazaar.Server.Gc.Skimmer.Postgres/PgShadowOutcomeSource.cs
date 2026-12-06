using Bazaar.Server.Skimmer.Data;
using Npgsql;

namespace Bazaar.Server.Gc.Skimmer.Postgres;

/// <summary>
/// The <see cref="IShadowOutcomeSource"/> over the GC log and <c>wake_decisions</c>. A decision is due once its message is older than the
/// window; the agent attended it when the agent itself posted a message in the same GC after it, inside the window. Acting without a
/// reply (a tool call, a PR) is not in the GC log, so it is not seen here; that needs the turn log (doc 13, "Measurement").
/// </summary>
public sealed class PgShadowOutcomeSource(NpgsqlDataSource dataSource) : IShadowOutcomeSource
{
    private const string _sql = """
        SELECT d.id, d.agent_id,
               EXISTS (SELECT 1 FROM gc_event r
                       WHERE r.gc_id = d.gc_id AND r.seq > d.seq AND r.kind = 'message' AND r.author_id = d.agent_id
                         AND r.created_at <= m.created_at + $2) AS attended
        FROM wake_decisions d
        JOIN gc_event m ON m.gc_id = d.gc_id AND m.seq = d.seq
        WHERE d.gc_id = $1 AND d.shadow AND m.created_at + $2 <= $3
          AND NOT EXISTS (SELECT 1 FROM gate_labels l WHERE l.decision_id = d.id AND l.source = 'outcome')
        ORDER BY d.created_at, d.id
        LIMIT $4
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutcomeCandidate>> ListDueAsync(Guid gcId, TimeSpan window, DateTimeOffset now, int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = window });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        var result = new List<OutcomeCandidate>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new OutcomeCandidate(reader.GetGuid(0), reader.GetGuid(1), reader.GetBoolean(2)));
        }

        return result;
    }
}
