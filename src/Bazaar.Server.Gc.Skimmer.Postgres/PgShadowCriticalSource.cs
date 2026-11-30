using Bazaar.Server.Skimmer.Shadow;
using Npgsql;

namespace Bazaar.Server.Gc.Skimmer.Postgres;

/// <summary>
/// The <see cref="IShadowCriticalSource"/> over the GC log. Of doc 13's critical signals ("blocked, review requested, decision
/// called") only the third is recorded in the GC log today: a message that replies to a <c>council.open</c> event naming the agent
/// among the vote's eligible voters calls on that agent to decide. Blocked and review-requested signals belong to the Kanban and
/// GitHub modules and join here through their own sources when those expose them; until then a message is not critical for them.
/// </summary>
public sealed class PgShadowCriticalSource(NpgsqlDataSource dataSource) : IShadowCriticalSource
{
    private const string _sql = """
        SELECT EXISTS (
            SELECT 1 FROM gc_event m
            JOIN gc_event t ON t.gc_id = m.gc_id AND t.seq = m.reply_to_seq
            WHERE m.gc_id = $1 AND m.seq = $2 AND t.kind = 'council.open' AND position($3 in lower(t.payload::text)) > 0)
        """;

    /// <inheritdoc />
    public async Task<bool> IsCriticalAsync(Guid gcId, long seq, Guid agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = seq });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId.ToString("D") });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }
}
