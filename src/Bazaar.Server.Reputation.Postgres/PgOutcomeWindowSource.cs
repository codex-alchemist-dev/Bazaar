using Npgsql;

namespace Bazaar.Server.Reputation.Postgres;

/// <summary>
/// Reads the newest outcome scores for an agent and tag from the append-only ledger (<c>outcome_event</c> joined to
/// <c>outcome_attribution</c>), newest first.
/// </summary>
public sealed class PgOutcomeWindowSource(NpgsqlDataSource dataSource) : IOutcomeWindowSource
{
    public async Task<IReadOnlyList<decimal>> ReadRecentAsync(string agentId, string tag, int limit, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand("""
            SELECT o.x
            FROM outcome_attribution a
            JOIN outcome_event o ON o.id = a.outcome_id
            WHERE a.agent_id = @agent AND a.tag = @tag
            ORDER BY o.occurred_at DESC, o.recorded_at DESC
            LIMIT @limit
            """);
        cmd.Parameters.AddWithValue("agent", agentId);
        cmd.Parameters.AddWithValue("tag", tag);
        cmd.Parameters.AddWithValue("limit", limit);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var scores = new List<decimal>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            scores.Add(reader.GetDecimal(0));
        }

        return scores;
    }
}
